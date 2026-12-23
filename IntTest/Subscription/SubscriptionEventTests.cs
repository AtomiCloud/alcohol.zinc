using App.Modules.Subscription.Data;
using App.Modules.Users.Data;
using App.StartUp.Database;
using Domain.Subscription;
using IntTest.Penalty;
using Microsoft.Extensions.Logging.Abstractions;
using NodaMoney;

namespace IntTest.Subscription;

// The subscription history as stored in Postgres (PENALTY_TEST_DB).
public class SubscriptionEventTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed subscription event tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(SubscriptionEventTests));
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

  [SkippableFact]
  public async Task Search_ReturnsOnlyTheUsersEvents_NewestFirst_InPages_WithTheChargeIntact()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var other = await SeedUser();
    var repo = new SubscriptionEventRepository(_db, NullLogger<SubscriptionEventRepository>.Instance);
    var t0 = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    // Created out of time order, so insertion order can't pass for newest first.
    await repo.Create(user, Event(SubscriptionEventTypes.Renewed, t0.AddDays(30), new Money(4.99m, "SGD")));
    await repo.Create(user, Event(SubscriptionEventTypes.Subscribed, t0, new Money(4.99m, "SGD"), "int_1", "sub-k"));
    await repo.Create(other, Event(SubscriptionEventTypes.Subscribed, t0.AddDays(40), null));
    await repo.Create(user, Event(SubscriptionEventTypes.CancelScheduled, t0.AddDays(35), null));

    var first = (await repo.Search(new SubscriptionEventSearch { UserId = user, Limit = 2 })).Get();
    var second = (await repo.Search(new SubscriptionEventSearch { UserId = user, Limit = 2, Skip = 2 })).Get();

    first.Select(e => e.Record.Type).Should().Equal(SubscriptionEventTypes.CancelScheduled,
      SubscriptionEventTypes.Renewed);
    var subscribed = second.Should().ContainSingle().Subject.Record;
    subscribed.Type.Should().Be(SubscriptionEventTypes.Subscribed);
    subscribed.Amount.Should().Be(new Money(4.99m, "SGD"));
    subscribed.IntentId.Should().Be("int_1");
    subscribed.ChargeKey.Should().Be("sub-k");
    subscribed.OccurredAtUtc.Should().Be(t0);
    first[0].Record.Amount.Should().BeNull();
  }

  private static SubscriptionEventRecord Event(string type, DateTime at, Money? amount, string? intent = null,
    string? key = null) => new()
  {
    Type = type, FromTier = "free", ToTier = "pro", Amount = amount, IntentId = intent, ChargeKey = key,
    OccurredAtUtc = at
  };

  private async Task<string> SeedUser()
  {
    var userId = $"user-{Guid.NewGuid():N}";
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    await _db.SaveChangesAsync();
    return userId;
  }
}
