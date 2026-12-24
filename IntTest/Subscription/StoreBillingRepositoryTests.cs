using App.Modules.Subscription.Data;
using App.Modules.Users.Data;
using App.StartUp.Database;
using Domain.Subscription;
using IntTest.Penalty;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Subscription;

// Store billing in Postgres (PENALTY_TEST_DB): the renewal scan and claim skip store rows, a second
// source is flagged once, and a webhook delivery is processed once.
public class StoreBillingRepositoryTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed store billing tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(StoreBillingRepositoryTests));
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
    await TestDb.DisposeAsync(_owned, _db);
  }

  [SkippableFact]
  public async Task RenewalScanAndClaim_TakeOnlyWebRows()
  {
    Skip.If(_conn == null, SkipReason);
    var repo = new SubscriptionRepository(_db, NullLogger<SubscriptionRepository>.Instance);
    var now = DateTime.UtcNow;
    var web = (await repo.Upsert(Due(await this.SeedUser(), SubscriptionSource.Web, now))).Get();
    var apple = (await repo.Upsert(Due(await this.SeedUser(), SubscriptionSource.Apple, now))).Get();
    var google = (await repo.Upsert(Due(await this.SeedUser(), SubscriptionSource.Google, now))).Get();

    var due = (await repo.GetDue(now, 10)).Get();

    due.Select(d => d.Id).Should().Equal(web.Id);
    (await repo.TryClaimRenewal(apple.Id, apple.Record.PeriodEnd, now.AddMinutes(5), now)).Get().Should().BeFalse();
    (await repo.TryClaimRenewal(google.Id, google.Record.PeriodEnd, now.AddMinutes(5), now)).Get().Should().BeFalse();
    (await repo.TryClaimRenewal(web.Id, web.Record.PeriodEnd, now.AddMinutes(5), now)).Get().Should().BeTrue();
  }

  // Two renewal passes ending the same row: only the first changes it, so only it emails "Ended".
  [SkippableFact]
  public async Task MarkCancelled_ChangesTheRowOnce()
  {
    Skip.If(_conn == null, SkipReason);
    var repo = new SubscriptionRepository(_db, NullLogger<SubscriptionRepository>.Instance);
    var sub = (await repo.Upsert(Due(await this.SeedUser(), SubscriptionSource.Web, DateTime.UtcNow))).Get();

    (await repo.MarkCancelled(sub.Id)).Get().Should().BeTrue();
    (await repo.MarkCancelled(sub.Id)).Get().Should().BeFalse();
    (await repo.GetByUserId(sub.Record.UserId)).Get()!.Record.Status.Should().Be(SubscriptionStatus.Cancelled);
  }

  [SkippableFact]
  public async Task StoreFields_RoundTrip_AndAnUpsertBackToWebClearsThem()
  {
    Skip.If(_conn == null, SkipReason);
    var repo = new SubscriptionRepository(_db, NullLogger<SubscriptionRepository>.Instance);
    var user = await this.SeedUser();
    var now = DateTime.UtcNow;
    var store = Due(user, SubscriptionSource.Google, now) with
    {
      StoreTransactionId = "GPA.1", StoreProductId = "pro_monthly", BillingRetry = true,
      ResumeAt = now.AddDays(30), EndReason = SubscriptionEndReasons.Paused
    };

    await repo.Upsert(store);
    var read = (await repo.GetByUserId(user)).Get()!.Record;
    await repo.Upsert(Due(user, SubscriptionSource.Web, now));
    var web = (await repo.GetByUserId(user)).Get()!.Record;

    read.Source.Should().Be(SubscriptionSource.Google);
    read.StoreTransactionId.Should().Be("GPA.1");
    read.BillingRetry.Should().BeTrue();
    read.EndReason.Should().Be(SubscriptionEndReasons.Paused);
    web.Source.Should().Be(SubscriptionSource.Web);
    web.StoreTransactionId.Should().BeNull();
    web.BillingRetry.Should().BeFalse();
  }

  [SkippableFact]
  public async Task Conflict_IsRecordedOncePerStoreTransaction()
  {
    Skip.If(_conn == null, SkipReason);
    var repo = new SubscriptionConflictRepository(_db, NullLogger<SubscriptionConflictRepository>.Instance);
    var user = await this.SeedUser();
    var record = new SubscriptionConflictRecord
    {
      Source = SubscriptionSource.Apple, TransactionId = "2000001", OccurredAt = DateTime.UtcNow, Resolved = false
    };

    (await repo.Create(user, record)).Get().Should().BeTrue();
    (await repo.Create(user, record)).Get().Should().BeFalse();
    (await repo.HasOpen(user)).Get().Should().BeTrue();
    (await repo.HasOpen(await this.SeedUser())).Get().Should().BeFalse();
  }

  [SkippableFact]
  public async Task WebhookDelivery_IsProcessedOnce_ButAFailedOneIsRetried()
  {
    Skip.If(_conn == null, SkipReason);
    var repo = new StoreEventRepository(_db, NullLogger<StoreEventRepository>.Instance);

    (await repo.Begin("evt-1", "RENEWAL", "u")).Get().Should().BeTrue();
    (await repo.Begin("evt-1", "RENEWAL", "u")).Get().Should().BeTrue(); // the first delivery never finished
    await repo.Done("evt-1");
    (await repo.Begin("evt-1", "RENEWAL", "u")).Get().Should().BeFalse();
  }

  [SkippableFact]
  public async Task OpenCheckout_IsTheNewestStartedOrPending_AndCompleteOpenClosesThemAll()
  {
    Skip.If(_conn == null, SkipReason);
    var repo = new SubscriptionCheckoutRepository(_db, NullLogger<SubscriptionCheckoutRepository>.Instance);
    var user = await this.SeedUser();
    var until = DateTime.UtcNow.AddHours(1);
    await repo.Create(user, new SubscriptionCheckoutRecord
      { Source = SubscriptionSource.Apple, Tier = "pro", Status = CheckoutStatus.Started, Until = until });
    var pending = (await repo.Create(user, new SubscriptionCheckoutRecord
      { Source = SubscriptionSource.Apple, Tier = "ultimate", Status = CheckoutStatus.Pending, Until = until })).Get();

    (await repo.GetOpen(user)).Get()!.Id.Should().Be(pending.Id);
    await repo.CompleteOpen(user);
    (await repo.GetOpen(user)).Get().Should().BeNull();
  }

  private static UserSubscriptionRecord Due(string user, SubscriptionSource source, DateTime now) => new()
  {
    UserId = user, Source = source, Tier = "pro", Status = SubscriptionStatus.Active,
    PeriodStart = now.AddDays(-31), PeriodEnd = now.AddDays(-1), CancelAtPeriodEnd = false
  };

  private async Task<string> SeedUser()
  {
    var userId = $"user-{Guid.NewGuid():N}";
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    await _db.SaveChangesAsync();
    return userId;
  }
}
