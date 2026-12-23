using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using App.StartUp.Options;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IntTest;

// One throwaway database per test, all on the SAME Postgres server, so DB-backed classes run side by side
// (xUnit's default) instead of one at a time.
//
//   * Scope(conn, label) gives a test instance its own database NAME: zit_<run id>_<random>_<label>. The label
//     only helps people read it; the random part is fresh per instance, so equal labels never share a database.
//   * CreateAsync(conn) / CreateEmptyAsync(conn) CREATE that database (a clone of a once-per-run template with
//     the schema, or an empty one) and return an owned handle. Creation never drops anything and fails if the
//     name exists; if it fails there is no handle. Disposing the handle drops that one database, on the server
//     it was created on, and nothing else.
//   * Templates are owned the same way, one per run and server, and are dropped when the process exits.
//   * A crash can leave databases behind; the command that removes exactly this run's is printed (and saved to
//     a file) before the first database is made.
internal static class TestDb
{
  private static readonly string Run = Guid.NewGuid().ToString("N")[..20];
  private static readonly ConcurrentDictionary<string, Lazy<Task<Owned>>> Templates = new();
  private static int _hooked;

  public static string? Scope(string? conn, string label) =>
    conn == null ? null : new NpgsqlConnectionStringBuilder(conn) { Database = Name(label) }.ConnectionString;

  public static string Name(string label)
  {
    var clean = new string(label.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
    return $"zit_{Run}_{Guid.NewGuid().ToString("N")[..8]}_{(clean.Length > 29 ? clean[..29] : clean)}"; // max 63
  }

  // The ONE place a connection string becomes settings: parsed by Npgsql, nothing is split by hand.
  public static DatabaseOption Options(string conn)
  {
    var b = new NpgsqlConnectionStringBuilder(conn);
    return new DatabaseOption
    {
      Host = b.Host!, Port = b.Port, Database = b.Database!, User = b.Username!, Password = b.Password!,
      AutoMigrate = false, Timeout = 30
    };
  }

  // The ZINC_DELETE_TEST_* server (same defaults as before), with a database name of this instance.
  public static string ZincDeleteConn(string label) =>
    new NpgsqlConnectionStringBuilder
    {
      Host = Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_DB")!,
      Port = int.Parse(Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_PORT") ?? "55432"),
      Username = Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_USER") ?? "test",
      Password = Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_PASS") ?? "test",
      Database = Name(label)
    }.ConnectionString;

  // The database named in conn, with the full schema.
  public static async Task<IAsyncDisposable> CreateAsync(string conn)
  {
    var target = new NpgsqlConnectionStringBuilder(conn);
    var key = $"{target.Host!.ToLowerInvariant()}:{target.Port}:{target.Username}";
    var template = await Templates.GetOrAdd(key, _ => new Lazy<Task<Owned>>(() => BuildTemplate(target, key))).Value;
    return await Make(target, template.Name);
  }

  // The database named in conn, empty (no schema), for a test that builds its own, e.g. by migrating.
  public static async Task<IAsyncDisposable> CreateEmptyAsync(string conn) =>
    await Make(new NpgsqlConnectionStringBuilder(conn), null);

  // The schema is created once per run and server, with the real MainDbContext model.
  private static async Task<Owned> BuildTemplate(NpgsqlConnectionStringBuilder target, string key)
  {
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8].ToLowerInvariant();
    var own = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = Name("tpl_" + hash) };
    var template = await Make(own, null);
    await using (var db = PenaltyIntegrationTests.NewContext(own.ConnectionString))
    {
      await db.Database.EnsureCreatedAsync();
      NpgsqlConnection.ClearPool((NpgsqlConnection)db.Database.GetDbConnection());
    }
    await using var admin = await template.OpenAdmin();
    // Clone-source rule: no session may be connected to the template. Wait (a deadline, not a test retry).
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (await Scalar(admin, $"SELECT count(*) FROM pg_stat_activity WHERE datname = '{template.Name}'") > 0)
    {
      if (DateTime.UtcNow > deadline) throw new TimeoutException($"sessions stayed connected to {template.Name}");
      await Task.Delay(20);
    }
    await Exec(admin, $"ALTER DATABASE {Q(template.Name)} WITH ALLOW_CONNECTIONS false");
    return template;
  }

  // Plain CREATE DATABASE (fails if the name exists, so there is no handle then).
  private static async Task<Owned> Make(NpgsqlConnectionStringBuilder target, string? template)
  {
    var owned = new Owned(target);
    await using (var admin = await owned.OpenAdmin())
    {
      Announce(target);
      await Exec(admin, $"CREATE DATABASE {Q(owned.Name)}" + (template == null ? "" : $" TEMPLATE {Q(template)}"));
    }
    return owned;
  }

  // Printed once, before anything is created: how to remove what a crashed run leaves.
  private static void Announce(NpgsqlConnectionStringBuilder s)
  {
    if (Interlocked.Exchange(ref _hooked, 1) == 1) return;
    AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
      foreach (var t in Templates.Values.Where(t => t.IsValueCreated && t.Value.IsCompletedSuccessfully))
        t.Value.Result.DisposeAsync().AsTask().GetAwaiter().GetResult();
    };
    var psql = $"psql -h {s.Host} -p {s.Port} -U {s.Username} -d postgres";
    var msg = $"TestDb run {Run}: if this run crashes, remove its leftover databases with:\n  {psql} -Atc " +
              $"\"SELECT format('DROP DATABASE %I WITH (FORCE);', datname) FROM pg_database WHERE datname LIKE 'zit\\_{Run}\\_%'\" | {psql}";
    Console.Error.WriteLine(msg);
    try { File.WriteAllText(Path.Combine(Path.GetTempPath(), $"zit-cleanup-{Run}.txt"), msg + "\n"); }
    catch (IOException) { /* the stderr copy is enough */ }
  }

  // The handle: the exact server and database it created. Disposing drops that database only.
  private sealed class Owned(NpgsqlConnectionStringBuilder target) : IAsyncDisposable
  {
    private readonly NpgsqlConnectionStringBuilder _target = new(target.ConnectionString);
    private int _dropped;
    public string Name => _target.Database!;

    // Short-lived maintenance connections on the server's `postgres` database, a bounded pool.
    public async Task<NpgsqlConnection> OpenAdmin()
    {
      var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(_target.ConnectionString)
        { Database = "postgres", MaxPoolSize = 16, Pooling = true }.ConnectionString);
      await c.OpenAsync();
      return c;
    }

    public async ValueTask DisposeAsync()
    {
      if (Interlocked.Exchange(ref _dropped, 1) == 1) return;
      NpgsqlConnection.ClearPool(new NpgsqlConnection(_target.ConnectionString));
      await using var admin = await OpenAdmin();
      await Exec(admin, $"DROP DATABASE IF EXISTS {Q(Name)} WITH (FORCE)");
    }
  }

  private static async Task Exec(NpgsqlConnection c, string sql)
  {
    await using var cmd = new NpgsqlCommand(sql, c);
    await cmd.ExecuteNonQueryAsync();
  }

  private static async Task<long> Scalar(NpgsqlConnection c, string sql)
  {
    await using var cmd = new NpgsqlCommand(sql, c);
    return (long)(await cmd.ExecuteScalarAsync())!;
  }

  private static string Q(string id) => "\"" + id.Replace("\"", "\"\"") + "\"";
}
