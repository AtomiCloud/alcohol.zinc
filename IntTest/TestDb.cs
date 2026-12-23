using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using App.StartUp.Options;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IntTest;

// One throwaway database per DB-backed test class, all on the SAME Postgres server, so classes run side by
// side (xUnit's default) instead of one at a time.
//
//   * Scope(conn, label) / Name(label) give a class its own database NAME: zit_<random run id>_<label>. The run
//     id is random per test process (80 bits), so names never collide with another run or with anything else.
//   * CreateAsync(conn) makes that database for ONE test as a clone of a template whose schema is built once per
//     process. It never drops anything first: if the name already exists, creation fails. A database is
//     recorded (with its exact server) only after its creation succeeded.
//   * Cleanup drops only recorded databases, on the server they were made on, when the process exits. A crash
//     can leave databases behind; the command that removes exactly this run's leftovers is printed (and saved
//     to a file) before the first database is made.
internal static class TestDb
{
  private static readonly string Run = Guid.NewGuid().ToString("N")[..20];
  private static readonly ConcurrentDictionary<string, (string Server, string Admin)> Made = new(); // database -> server identity + admin conn
  private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Templates = new();
  private static int _hooked;

  public static string? Scope(string? conn, string label) =>
    conn == null ? null : new NpgsqlConnectionStringBuilder(conn) { Database = Name(label) }.ConnectionString;

  public static string Name(string label)
  {
    var clean = new string(label.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
    // Postgres names stop at 63 bytes; a label that was cut or rewritten gets a hash so two labels cannot collide.
    if (clean.Length > 36 || clean != label.ToLowerInvariant()) clean = clean[..Math.Min(clean.Length, 25)] + "_" + Hash(label);
    return $"zit_{Run}_{clean}";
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

  // The ZINC_DELETE_TEST_* server (same defaults as before), with a database of this run.
  public static string ZincDeleteConn(string label) =>
    new NpgsqlConnectionStringBuilder
    {
      Host = Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_DB")!,
      Port = int.Parse(Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_PORT") ?? "55432"),
      Username = Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_USER") ?? "test",
      Password = Environment.GetEnvironmentVariable("ZINC_DELETE_TEST_PASS") ?? "test",
      Database = Name(label)
    }.ConnectionString;

  // A fresh database with the full schema, for the database named in conn.
  public static async Task CreateAsync(string conn)
  {
    var target = new NpgsqlConnectionStringBuilder(conn);
    var template = await Templates.GetOrAdd(Key(target),
      _ => new Lazy<Task<string>>(() => BuildTemplate(target))).Value;
    await Make(target, target.Database!, template);
  }

  // An empty database (no schema) for a test that builds its own, e.g. by migrating.
  public static Task CreateEmptyAsync(string conn)
  {
    var target = new NpgsqlConnectionStringBuilder(conn);
    return Make(target, target.Database!, null);
  }

  private static string Key(NpgsqlConnectionStringBuilder t) => $"{t.Host!.ToLowerInvariant()}:{t.Port}:{t.Username}";

  private static string Hash(string s) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..10].ToLowerInvariant();

  // The schema is created once, with the real MainDbContext model, in a database nobody connects to afterwards.
  private static async Task<string> BuildTemplate(NpgsqlConnectionStringBuilder target)
  {
    var name = Name("tpl_" + Hash(Key(target)));
    await Make(target, name, null);
    var own = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = name };
    await using (var db = PenaltyIntegrationTests.NewContext(own.ConnectionString))
    {
      await db.Database.EnsureCreatedAsync();
      NpgsqlConnection.ClearPool((NpgsqlConnection)db.Database.GetDbConnection());
    }
    await using var admin = await Open(target);
    // Clone-source rule: no session may be connected to the template. Wait (deadline, not a retry of a test).
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (await Count(admin, name) > 0)
    {
      if (DateTime.UtcNow > deadline) throw new TimeoutException($"sessions stayed connected to template {name}");
      await Task.Delay(20);
    }
    await Exec(admin, $"ALTER DATABASE {Q(name)} WITH ALLOW_CONNECTIONS false");
    return name;
  }

  // Plain CREATE DATABASE (fails when the name exists); recorded only after it worked.
  private static async Task Make(NpgsqlConnectionStringBuilder server, string name, string? template)
  {
    await using (var admin = await Open(server))
    {
      Announce(server);
      await Exec(admin, $"CREATE DATABASE {Q(name)}" + (template == null ? "" : $" TEMPLATE {Q(template)}"));
    }
    Made[name] = (Key(server), Admin(server).ConnectionString);
  }

  // The only disposal: drops the database of db if THIS run created it, on that very server, closes its pool
  // first, and forgets it after the drop worked. A database this run did not create is never touched.
  public static async Task DropAsync(DbContext? db)
  {
    var conn = db?.Database.GetConnectionString();
    if (conn == null) return;
    var target = new NpgsqlConnectionStringBuilder(conn);
    var name = target.Database!;
    if (!Made.TryGetValue(name, out var made) || made.Server != Key(target)) return;
    await db!.Database.CloseConnectionAsync();
    NpgsqlConnection.ClearPool((NpgsqlConnection)db.Database.GetDbConnection());
    await using (var admin = new NpgsqlConnection(made.Admin))
    {
      await admin.OpenAsync();
      await Exec(admin, $"DROP DATABASE IF EXISTS {Q(name)} WITH (FORCE)");
    }
    Made.TryRemove(name, out _);
  }

  // Printed once, before anything is created: how to remove what a crashed run of this process leaves.
  private static void Announce(NpgsqlConnectionStringBuilder s)
  {
    if (Interlocked.Exchange(ref _hooked, 1) == 1) return;
    AppDomain.CurrentDomain.ProcessExit += (_, _) => DropAll();
    var cmd = $"psql -h {s.Host} -p {s.Port} -U {s.Username} -d postgres -Atc " +
              $"\"SELECT format('DROP DATABASE %I WITH (FORCE);', datname) FROM pg_database WHERE datname LIKE 'zit\\_{Run}\\_%'\" | " +
              $"psql -h {s.Host} -p {s.Port} -U {s.Username} -d postgres";
    var msg = $"TestDb run {Run}: if this run crashes, remove its leftover databases with:\n  {cmd}";
    Console.Error.WriteLine(msg);
    try { File.WriteAllText(Path.Combine(Path.GetTempPath(), $"zit-cleanup-{Run}.txt"), msg + "\n"); }
    catch (IOException) { /* the stderr copy is enough */ }
  }

  private static void DropAll()
  {
    foreach (var (name, (_, admin)) in Made)
      try
      {
        using var c = new NpgsqlConnection(admin);
        c.Open();
        using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Q(name)} WITH (FORCE)", c);
        cmd.ExecuteNonQuery();
      }
      catch (Exception e) { Console.Error.WriteLine($"TestDb: could not drop {name}: {e.Message}"); }
  }

  // Short-lived maintenance connections with a bounded pool (one per concurrent class at most).
  private static NpgsqlConnectionStringBuilder Admin(NpgsqlConnectionStringBuilder t) =>
    new(t.ConnectionString) { Database = "postgres", MaxPoolSize = 16, Pooling = true };

  private static async Task<NpgsqlConnection> Open(NpgsqlConnectionStringBuilder t)
  {
    var c = new NpgsqlConnection(Admin(t).ConnectionString);
    await c.OpenAsync();
    return c;
  }

  private static async Task Exec(NpgsqlConnection c, string sql)
  {
    await using var cmd = new NpgsqlCommand(sql, c);
    await cmd.ExecuteNonQueryAsync();
  }

  private static async Task<long> Count(NpgsqlConnection c, string db)
  {
    await using var cmd = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = @n", c);
    cmd.Parameters.AddWithValue("n", db);
    return (long)(await cmd.ExecuteScalarAsync())!;
  }

  private static string Q(string id) => "\"" + id.Replace("\"", "\"\"") + "\"";
}
