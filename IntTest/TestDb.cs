using System.Collections.Concurrent;
using System.Diagnostics;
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
//   * Scope(conn, label) gives a class its own database NAME on the server named by the env connection string
//     (PENALTY_TEST_DB / NFC_TAG_TEST_DB / ROUTINE_TEST_DB / ZINC_DELETE_TEST_*). The name is unique per test
//     process, so two runs against one server do not collide either.
//   * CreateAsync(conn) makes that database fresh for ONE test: a clone of a template whose schema was built
//     once per process (EnsureCreated of the real MainDbContext). Each test still gets an empty, fully created
//     schema, and still drops it in DisposeAsync; only the repeated schema DDL is gone.
//   * Cleanup: every database made by this process is dropped when the process exits, whether tests passed or
//     failed. After a hard kill, the next run drops the leftovers of dead processes of this machine.
//
// Name shape: zit_<machine hash>_<pid>_<label>. A class that needs a database of its own beyond the one it is
// scoped to (e.g. a migration test) calls Scope again with a new label.
internal static class TestDb
{
  private const string Prefix = "zit_";
  private static readonly string Machine = Hash(Environment.MachineName)[..4];
  private static readonly string Owner = $"{Machine}_{Environment.ProcessId}";
  private static readonly ConcurrentDictionary<string, byte> Made = new();
  private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Templates = new();
  private static readonly ConcurrentDictionary<string, Lazy<Task>> Swept = new();
  private static int _exitHooked;

  public static string? Scope(string? conn, string label)
  {
    if (conn == null) return null;
    return new NpgsqlConnectionStringBuilder(conn) { Database = Name(label) }.ConnectionString;
  }

  public static string Name(string label)
  {
    var clean = new string(label.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
    // Postgres identifiers are 63 bytes; keep the unique part and shorten the label, with a hash so that two
    // long labels sharing a start still differ.
    var head = $"{Prefix}{Owner}_";
    var room = 63 - head.Length;
    if (clean.Length > room) clean = clean[..(room - 9)] + "_" + Hash(label)[..8];
    var name = head + clean;
    HookExit();
    Made[name] = 0;
    return name;
  }

  public static string Conn(DatabaseOption o) =>
    new NpgsqlConnectionStringBuilder
    {
      Host = o.Host, Port = o.Port, Username = o.User, Password = o.Password, Database = o.Database
    }.ConnectionString;

  // A fresh database with the full schema, for the database named in conn.
  public static async Task CreateAsync(string conn)
  {
    var target = new NpgsqlConnectionStringBuilder(conn);
    await SweepOnce(target);
    var template = await Template(target);
    await using var admin = await OpenAdmin(target);
    await Exec(admin, $"DROP DATABASE IF EXISTS {Q(target.Database!)} WITH (FORCE)");
    await Exec(admin, $"CREATE DATABASE {Q(target.Database!)} TEMPLATE {Q(template)}");
  }

  private static Task<string> Template(NpgsqlConnectionStringBuilder target)
  {
    var key = $"{target.Host}:{target.Port}:{target.Username}";
    return Templates.GetOrAdd(key, _ => new Lazy<Task<string>>(() => BuildTemplate(target))).Value;
  }

  // The schema is created once, with the real MainDbContext model, in a database nobody connects to afterwards.
  private static async Task<string> BuildTemplate(NpgsqlConnectionStringBuilder target)
  {
    var name = Name($"tpl_{target.Port}");
    var own = new NpgsqlConnectionStringBuilder(target.ConnectionString) { Database = name };
    await using (var admin = await OpenAdmin(target))
    {
      await Exec(admin, $"DROP DATABASE IF EXISTS {Q(name)} WITH (FORCE)");
      await Exec(admin, $"CREATE DATABASE {Q(name)}");
    }
    await using (var db = PenaltyIntegrationTests.NewContext(own.ConnectionString))
    {
      await db.Database.EnsureCreatedAsync();
      NpgsqlConnection.ClearPool((NpgsqlConnection)db.Database.GetDbConnection());
    }
    await using (var admin = await OpenAdmin(target))
    {
      // Clone-source rule: no session may be connected to the template. Wait for the server to drop ours
      // (a deadline, not a retry of any test), then forbid new connections.
      var deadline = DateTime.UtcNow.AddSeconds(30);
      while (await Scalar(admin, "SELECT count(*) FROM pg_stat_activity WHERE datname = @n", ("n", name)) > 0)
      {
        if (DateTime.UtcNow > deadline) throw new TimeoutException($"sessions stayed connected to template {name}");
        await Task.Delay(20);
      }
      await Exec(admin, $"ALTER DATABASE {Q(name)} WITH ALLOW_CONNECTIONS false");
    }
    return name;
  }

  // Drop databases that a killed run of this machine left behind (owner process no longer exists).
  private static Task SweepOnce(NpgsqlConnectionStringBuilder target)
  {
    var key = $"{target.Host}:{target.Port}:{target.Username}";
    return Swept.GetOrAdd(key, _ => new Lazy<Task>(async () =>
    {
      await using var admin = await OpenAdmin(target);
      var names = new List<string>();
      await using (var cmd = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname LIKE 'zit\\_%'", admin))
      await using (var r = await cmd.ExecuteReaderAsync())
        while (await r.ReadAsync()) names.Add(r.GetString(0));
      foreach (var n in names)
      {
        var p = n.Split('_');
        if (p.Length < 4 || p[1] != Machine || !int.TryParse(p[2], out var pid) || pid == Environment.ProcessId) continue;
        if (Alive(pid)) continue;
        await Exec(admin, $"DROP DATABASE IF EXISTS {Q(n)} WITH (FORCE)");
      }
    })).Value;
  }

  private static bool Alive(int pid)
  {
    try { using var _ = Process.GetProcessById(pid); return true; }
    catch (ArgumentException) { return false; }
  }

  private static void HookExit()
  {
    if (Interlocked.Exchange(ref _exitHooked, 1) == 1) return;
    AppDomain.CurrentDomain.ProcessExit += (_, _) => DropAll();
  }

  private static void DropAll()
  {
    // Servers seen by this process: one admin connection each, built from the templates' keys is not enough
    // (Scope may name databases never created), so use the last known endpoint per key.
    foreach (var s in Servers.Values)
    {
      try
      {
        using var admin = new NpgsqlConnection(Admin(s).ConnectionString);
        admin.Open();
        foreach (var n in Made.Keys)
          using (var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Q(n)} WITH (FORCE)", admin))
            cmd.ExecuteNonQuery();
      }
      catch (Exception e) { Console.Error.WriteLine($"TestDb cleanup failed: {e.Message}"); }
    }
  }

  private static readonly ConcurrentDictionary<string, NpgsqlConnectionStringBuilder> Servers = new();

  private static async Task<NpgsqlConnection> OpenAdmin(NpgsqlConnectionStringBuilder target)
  {
    Servers[$"{target.Host}:{target.Port}:{target.Username}"] = target;
    var c = new NpgsqlConnection(Admin(target).ConnectionString);
    await c.OpenAsync();
    return c;
  }

  // Short-lived maintenance connections: a small pool so 16 classes never hold 16 admin sessions.
  private static NpgsqlConnectionStringBuilder Admin(NpgsqlConnectionStringBuilder t) =>
    new(t.ConnectionString) { Database = "postgres", MaxPoolSize = 4, Pooling = true };

  private static async Task Exec(NpgsqlConnection c, string sql)
  {
    await using var cmd = new NpgsqlCommand(sql, c);
    await cmd.ExecuteNonQueryAsync();
  }

  private static async Task<long> Scalar(NpgsqlConnection c, string sql, (string, string) arg)
  {
    await using var cmd = new NpgsqlCommand(sql, c);
    cmd.Parameters.AddWithValue(arg.Item1, arg.Item2);
    return (long)(await cmd.ExecuteScalarAsync())!;
  }

  private static string Q(string id) => "\"" + id.Replace("\"", "\"\"") + "\"";

  private static string Hash(string s) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}
