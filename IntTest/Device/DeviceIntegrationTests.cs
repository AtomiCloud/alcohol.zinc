using App.Modules.Device.Data;
using App.Modules.Users.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Device;
using FluentAssertions;
using IntTest.Penalty;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Device;

public class DeviceIntegrationTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed device tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(DeviceIntegrationTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  public async Task InitializeAsync()
  {
    if (_conn == null) return;
    _db = PenaltyIntegrationTests.NewContext(_conn);
    _owned = await TestDb.CreateAsync(_conn);
  }

  public async Task DisposeAsync()
  {
    if (_conn == null) return;
    if (_owned != null) await _owned.DisposeAsync();
    await _db.DisposeAsync();
  }

  // One phone, two accounts: the token follows whoever signed in last, so pushes never reach the
  // previous account, and that account can't unregister the phone from the new one.
  [SkippableFact]
  public async Task Token_MovesToTheLatestUser_AndOnlyItsOwnerCanDeleteIt()
  {
    Skip.If(_conn == null, SkipReason);
    foreach (var id in new[] { "ana", "ben" })
      _db.Users.Add(new UserData { Id = id, Username = id, Email = $"{id}@test.local" });
    await _db.SaveChangesAsync();
    var repo = new DeviceRepository(_db, NullLogger<DeviceRepository>.Instance);
    var now = new DateTime(2027, 3, 1, 4, 0, 0, DateTimeKind.Utc);

    await repo.Upsert("ana", new DeviceRecord { Token = "tok-1", Platform = "ios" }, now);
    await repo.Upsert("ben", new DeviceRecord { Token = "tok-1", Platform = "android" }, now.AddMinutes(5));

    var anas = (await repo.ListForUsers(["ana"])).Get();
    var bens = (await repo.ListForUsers(["ben"])).Get();
    anas.Should().BeEmpty();
    bens.Should().ContainSingle().Which.Record.Platform.Should().Be("android");

    (await repo.Delete("ana", "tok-1")).Get().Should().BeNull();
    (await repo.ListForUsers(["ben"])).Get().Should().ContainSingle();
    (await repo.Delete("ben", "tok-1")).Get().Should().NotBeNull();
    (await repo.ListForUsers(["ben"])).Get().Should().BeEmpty();
  }
}
