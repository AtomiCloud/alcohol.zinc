using Domain.Subscription;
using Microsoft.Extensions.Logging.Abstractions;
using UnitTest.Notification;

namespace UnitTest.Subscription;

// Store billing: the plan row follows what RevenueCat's REST API says, events only add what they
// alone know, a second paid source is flagged instead of written, and zinc's own web billing never
// touches a store row.
public class StoreBillingTests
{
  private const string U = "user-1";
  private static readonly DateTime Now = DateTime.UtcNow;

  private sealed class Rig
  {
    public FakeSubscriptionRepository Repo { get; }
    public FakeStoreCustomerApi Api { get; } = new();
    public FakeCheckoutRepository Checkouts { get; } = new();
    public FakeConflictRepository Conflicts { get; } = new();
    public RecordingSubscriptionEventRepository Events { get; } = new();
    public RecordingFreezeCapService Freezes { get; }
    public RecordingHabitPauseService Habits { get; }
    public RecordingVacationService Vacations { get; }
    public StoreBillingService Svc { get; }

    public Rig(params UserSubscriptionPrincipal[] rows)
    {
      this.Repo = new FakeSubscriptionRepository(rows);
      this.Freezes = new RecordingFreezeCapService(this.Repo);
      this.Habits = new RecordingHabitPauseService(this.Repo);
      this.Vacations = new RecordingVacationService(this.Repo);
      this.Svc = new StoreBillingService(this.Repo, FakePlanProvider.Default(), this.Api, this.Checkouts,
        this.Conflicts, new FakeStoreBillingPolicy(), this.Effects(), NullLogger<StoreBillingService>.Instance);
    }

    public SubscriptionEffects Effects() => new(this.Freezes, this.Vacations, this.Habits, this.Events,
      NullLogger<SubscriptionEffects>.Instance);

    public UserSubscriptionRecord Row => this.Repo.Row(U)!.Record;

    public IEnumerable<string> EventTypes => this.Events.Events.Select(e => e.Record.Type);

    public void Store(string tier, StoreSubscription sub) => this.Api.Customers[U] = FakeStoreCustomerApi.One(tier, sub);
  }

  private static StoreSubscription Sub(string product = "pro_monthly", SubscriptionSource source = SubscriptionSource.Apple,
    int expiresInDays = 20, DateTime? unsubscribed = null, DateTime? billingIssue = null, DateTime? grace = null,
    DateTime? refunded = null, DateTime? autoResume = null) => new()
  {
    ProductId = product, Source = source, PurchasedAt = Now.AddDays(expiresInDays - 30),
    ExpiresAt = Now.AddDays(expiresInDays), UnsubscribedAt = unsubscribed, BillingIssueAt = billingIssue,
    GraceEndsAt = grace, RefundedAt = refunded, AutoResumeAt = autoResume, TransactionId = "txn-1"
  };

  private static StoreEventHint Hint(string type, DateTime at, string? newProduct = null, string? expiration = null) =>
    new() { Type = type, OccurredAt = at, NewProductId = newProduct, ExpirationReason = expiration, OriginalTransactionId = "orig-1" };

  private static UserSubscriptionPrincipal WebRow(string tier = "pro", int endsInDays = 10,
    SubscriptionStatus status = SubscriptionStatus.Active) => new()
  {
    Id = Guid.NewGuid(), CreatedAt = Now, UpdatedAt = Now,
    Record = new UserSubscriptionRecord
    {
      UserId = U, Tier = tier, Status = status, PeriodStart = Now.AddDays(endsInDays - 30),
      PeriodEnd = Now.AddDays(endsInDays), CancelAtPeriodEnd = false
    }
  };

  // --- What RevenueCat's state means -------------------------------------------------------------

  [Fact]
  public async Task TestStorePurchase_TakesTheStoreOfItsCheckout()
  {
    var rig = new Rig();
    rig.Api.TestStore = true;
    await rig.Svc.StartCheckout(U, "pro", SubscriptionSource.Apple);
    rig.Store("pro", Sub(source: SubscriptionSource.Google));

    await rig.Svc.Sync(U);

    rig.Row.Source.Should().Be(SubscriptionSource.Apple);
    rig.Row.Tier.Should().Be("pro");
  }

  [Fact]
  public void State_GooglePlanReportedWithItsBasePlan_StillFindsTheTier()
  {
    var customer = new StoreCustomer
    {
      Entitlements = new Dictionary<string, string> { ["ultimate"] = "ultimate_monthly:monthly" },
      Subscriptions = new Dictionary<string, StoreSubscription>
      {
        ["ultimate_monthly"] = Sub("ultimate_monthly", SubscriptionSource.Google)
      }
    };

    var snap = StoreState.From(customer, FakePlanProvider.Default(), Now)!;

    snap.Tier.Should().Be("ultimate");
    snap.Source.Should().Be(SubscriptionSource.Google);
    snap.Status.Should().Be(SubscriptionStatus.Active);
  }

  [Fact]
  public void State_UnknownEntitlement_IsNoStorePlan()
  {
    var customer = new StoreCustomer
    {
      Entitlements = new Dictionary<string, string> { ["gold"] = "pro_monthly" },
      Subscriptions = new Dictionary<string, StoreSubscription> { ["pro_monthly"] = Sub() }
    };

    StoreState.From(customer, FakePlanProvider.Default(), Now).Should().BeNull();
  }

  [Fact]
  public void State_GoogleAccountHold_IsRetryingWithoutAccess_AndStillHoldsTheBilling()
  {
    var snap = StoreState.From(FakeStoreCustomerApi.One("pro",
      Sub(source: SubscriptionSource.Google, expiresInDays: -3, billingIssue: Now.AddDays(-3))), FakePlanProvider.Default(), Now)!;

    snap.HasAccess.Should().BeFalse();
    snap.BillingRetry.Should().BeTrue();
    snap.Holds.Should().BeTrue();
    snap.EndReason.Should().BeNull();
  }

  [Fact]
  public void State_BillingGrace_KeepsAccessUntilTheStoresGraceEnd()
  {
    var graceEnd = Now.AddDays(10);
    var snap = StoreState.From(FakeStoreCustomerApi.One("pro",
      Sub(expiresInDays: -2, billingIssue: Now.AddDays(-2), grace: graceEnd)), FakePlanProvider.Default(), Now)!;

    snap.Status.Should().Be(SubscriptionStatus.Grace);
    snap.GraceEndsAt.Should().Be(graceEnd);
  }

  [Fact]
  public void State_GooglePause_ScheduledKeepsAccess_StartedHoldsWithoutAccess()
  {
    var resume = Now.AddDays(40);
    var scheduled = StoreState.From(FakeStoreCustomerApi.One("pro",
      Sub(source: SubscriptionSource.Google, expiresInDays: 5, autoResume: resume)), FakePlanProvider.Default(), Now)!;
    var paused = StoreState.From(FakeStoreCustomerApi.One("pro",
      Sub(source: SubscriptionSource.Google, expiresInDays: -5, autoResume: resume)), FakePlanProvider.Default(), Now)!;

    scheduled.Status.Should().Be(SubscriptionStatus.Active);
    scheduled.PauseAt.Should().Be(Now.AddDays(5));
    paused.HasAccess.Should().BeFalse();
    paused.ResumeAt.Should().Be(resume);
    paused.Holds.Should().BeTrue();
  }

  [Fact]
  public void State_RefundInsideThePeriod_EndsAccessNow()
  {
    var snap = StoreState.From(FakeStoreCustomerApi.One("pro", Sub(expiresInDays: 20, refunded: Now.AddHours(-1))),
      FakePlanProvider.Default(), Now)!;

    snap.HasAccess.Should().BeFalse();
    snap.EndReason.Should().Be(SubscriptionEndReasons.Refunded);
  }

  // --- Webhook state changes ------------------------------------------------------------------------

  [Fact]
  public async Task Purchase_CreatesAStoreRow_GrantsFreezes_AndClosesTheCheckout()
  {
    var rig = new Rig();
    var attempt = (await rig.Svc.StartCheckout(U, "pro", SubscriptionSource.Apple)).Get();
    rig.Store("pro", Sub());

    await rig.Svc.Sync(U, Hint("INITIAL_PURCHASE", Now));

    rig.Row.Source.Should().Be(SubscriptionSource.Apple);
    rig.Row.Tier.Should().Be("pro");
    rig.Row.Status.Should().Be(SubscriptionStatus.Active);
    rig.Row.StoreTransactionId.Should().Be("orig-1");
    rig.EventTypes.Should().Equal(SubscriptionEventTypes.Subscribed);
    rig.Freezes.PurchaseCalls.Should().ContainSingle();
    rig.Checkouts.Rows.Single(r => r.Id == attempt.Id).Record.Status.Should().Be(CheckoutStatus.Completed);
  }

  [Fact]
  public async Task RepeatedWebhook_ChangesNothingMore()
  {
    var rig = new Rig();
    rig.Store("pro", Sub());
    var hint = Hint("INITIAL_PURCHASE", Now);

    await rig.Svc.Sync(U, hint);
    var first = rig.Row;
    await rig.Svc.Sync(U, hint);

    rig.Row.Should().BeEquivalentTo(first);
    rig.EventTypes.Should().ContainSingle();
    rig.Freezes.PurchaseCalls.Should().ContainSingle();
  }

  [Fact]
  public async Task StoreDowngrade_IsScheduled_AndALateOlderEventCantUndoIt()
  {
    var rig = new Rig();
    rig.Store("ultimate", Sub("ultimate_monthly"));
    await rig.Svc.Sync(U, Hint("INITIAL_PURCHASE", Now.AddDays(-10)));

    // The user picked Ultimate again (t1), then Pro (t2); the t2 event arrives first.
    await rig.Svc.Sync(U, Hint("PRODUCT_CHANGE", Now.AddMinutes(-1), "pro_monthly"));
    await rig.Svc.Sync(U, Hint("PRODUCT_CHANGE", Now.AddMinutes(-2), "ultimate_monthly"));

    rig.Row.Tier.Should().Be("ultimate");
    rig.Row.NextTier.Should().Be("pro");
    rig.Row.StoreEventAt.Should().Be(Now.AddMinutes(-1));
    rig.EventTypes.Should().Equal(SubscriptionEventTypes.Subscribed, SubscriptionEventTypes.DowngradeScheduled);
  }

  [Fact]
  public async Task DowngradeLandsAtRenewal_PausesHabitsOverTheNewLimit()
  {
    var rig = new Rig();
    rig.Store("ultimate", Sub("ultimate_monthly", expiresInDays: 1));
    await rig.Svc.Sync(U);
    await rig.Svc.Sync(U, Hint("PRODUCT_CHANGE", Now, "pro_monthly"));

    rig.Api.Customers[U] = new StoreCustomer
    {
      Entitlements = new Dictionary<string, string> { ["pro"] = "pro_monthly" },
      Subscriptions = new Dictionary<string, StoreSubscription>
      {
        ["pro_monthly"] = Sub("pro_monthly", expiresInDays: 31),
        ["ultimate_monthly"] = Sub("ultimate_monthly", expiresInDays: -1)
      }
    };
    await rig.Svc.Sync(U, Hint("RENEWAL", Now.AddMinutes(1)));

    rig.Row.Tier.Should().Be("pro");
    rig.Row.NextTier.Should().BeNull();
    rig.EventTypes.Last().Should().Be(SubscriptionEventTypes.DowngradeApplied);
    rig.Habits.FitCalls.Should().ContainSingle().Which.RowAtCall!.Tier.Should().Be("pro");
  }

  [Fact]
  public async Task CancelInTheStore_SchedulesTheDrop_KeepsTheHabitChoice_AndUndoClearsIt()
  {
    var rig = new Rig();
    rig.Store("pro", Sub());
    await rig.Svc.Sync(U);

    rig.Store("pro", Sub(unsubscribed: Now));
    await rig.Svc.Sync(U, Hint("CANCELLATION", Now));
    rig.Row.CancelAtPeriodEnd.Should().BeTrue();
    await rig.Repo.SetKeepHabits(rig.Repo.Row(U)!.Id, [Guid.NewGuid()]);
    await rig.Svc.Sync(U, Hint("BILLING_ISSUE", Now.AddMinutes(1)));
    rig.Row.KeepHabitIds.Should().ContainSingle();

    rig.Store("pro", Sub());
    await rig.Svc.Sync(U, Hint("UNCANCELLATION", Now.AddMinutes(2)));

    rig.Row.CancelAtPeriodEnd.Should().BeFalse();
    rig.Row.KeepHabitIds.Should().BeNull();
    rig.EventTypes.Should().Equal(SubscriptionEventTypes.Subscribed, SubscriptionEventTypes.CancelScheduled,
      SubscriptionEventTypes.ChangeUndone);
  }

  [Fact]
  public async Task Expiry_DropsToFree()
  {
    var rig = new Rig();
    rig.Store("pro", Sub(expiresInDays: 1, unsubscribed: Now.AddDays(-5)));
    await rig.Svc.Sync(U);

    rig.Store("pro", Sub(expiresInDays: -1, unsubscribed: Now.AddDays(-5)));
    await rig.Svc.Sync(U, Hint("EXPIRATION", Now, expiration: "UNSUBSCRIBE"));

    rig.Row.Status.Should().Be(SubscriptionStatus.Cancelled);
    rig.Row.EndReason.Should().Be(SubscriptionEndReasons.Expired);
    rig.EventTypes.Last().Should().Be(SubscriptionEventTypes.Cancelled);
    rig.Habits.FitCalls.Should().ContainSingle();
    rig.Vacations.CancelCalls.Should().ContainSingle();
  }

  [Fact]
  public async Task StoreEndsAccessWithoutRefund_IsRevoked()
  {
    var rig = new Rig();
    rig.Store("pro", Sub());
    await rig.Svc.Sync(U);

    rig.Store("pro", Sub(expiresInDays: -1));
    await rig.Svc.Sync(U, Hint("EXPIRATION", Now, expiration: "DEVELOPER_INITIATED"));

    rig.Row.EndReason.Should().Be(SubscriptionEndReasons.Revoked);
    rig.EventTypes.Last().Should().Be(SubscriptionEventTypes.Revoked);
  }

  [Fact]
  public async Task StorePurchaseWhileAWebPlanHolds_IsFlaggedOnce_AndNeverWritten()
  {
    var web = WebRow();
    var rig = new Rig(web);
    rig.Store("ultimate", Sub("ultimate_monthly", SubscriptionSource.Google));

    await rig.Svc.Sync(U, Hint("INITIAL_PURCHASE", Now));
    await rig.Svc.Sync(U, Hint("RENEWAL", Now.AddMinutes(1)));

    rig.Row.Should().BeEquivalentTo(web.Record);
    rig.Conflicts.Rows.Should().ContainSingle().Which.Record.Source.Should().Be(SubscriptionSource.Google);
    rig.EventTypes.Should().BeEmpty();
  }

  [Fact]
  public async Task PayingInBothStores_KeepsFollowingTheFirst_AndFlagsTheOther()
  {
    var rig = new Rig();
    rig.Store("pro", Sub());
    await rig.Svc.Sync(U);

    rig.Api.Customers[U] = new StoreCustomer
    {
      Entitlements = new Dictionary<string, string> { ["pro"] = "pro_monthly", ["ultimate"] = "ultimate_monthly" },
      Subscriptions = new Dictionary<string, StoreSubscription>
      {
        ["pro_monthly"] = Sub(expiresInDays: 25, unsubscribed: Now),
        ["ultimate_monthly"] = Sub("ultimate_monthly", SubscriptionSource.Google) with { TransactionId = "GPA.9" }
      }
    };
    await rig.Svc.Sync(U);

    rig.Row.Source.Should().Be(SubscriptionSource.Apple);
    rig.Row.Tier.Should().Be("pro");
    rig.Row.CancelAtPeriodEnd.Should().BeTrue(); // the Apple plan's own change still lands
    rig.Conflicts.Rows.Should().ContainSingle().Which.Record.TransactionId.Should().Be("GPA.9");
  }

  [Fact]
  public async Task StorePlanAfterAnEndedWebPlan_TakesTheRow()
  {
    var rig = new Rig(WebRow(endsInDays: -30, status: SubscriptionStatus.Cancelled));
    rig.Store("pro", Sub());

    await rig.Svc.Sync(U);

    rig.Row.Source.Should().Be(SubscriptionSource.Apple);
    rig.Conflicts.Rows.Should().BeEmpty();
  }

  // --- One paid source at a time ------------------------------------------------------------------

  [Fact]
  public async Task WebSubscribe_IsBlocked_WhileGoogleRetriesAPayment()
  {
    var rig = new Rig();
    rig.Store("pro", Sub(source: SubscriptionSource.Google, expiresInDays: -3, billingIssue: Now.AddDays(-3)));
    await rig.Svc.Sync(U);
    var payment = FakeSubscriptionPaymentService.Succeeds("int_1");

    var result = await WebBilling(rig, payment).Subscribe(U, "pro");

    result.FailureOrDefault().Should().BeOfType<SubscriptionSourceConflictException>()
      .Which.Holder.Should().Be(SubscriptionSource.Google);
    payment.ChargeCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task WebSubscribe_IsBlocked_WhileAStorePurchaseIsInFlight()
  {
    var rig = new Rig();
    await rig.Svc.StartCheckout(U, "pro", SubscriptionSource.Apple);
    var payment = FakeSubscriptionPaymentService.Succeeds("int_1");

    var result = await WebBilling(rig, payment).Subscribe(U, "pro");

    result.FailureOrDefault().Should().BeOfType<SubscriptionSourceConflictException>();
    payment.ChargeCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task WebCancel_RefusesAStorePlan()
  {
    var rig = new Rig();
    rig.Store("pro", Sub());
    await rig.Svc.Sync(U);

    var result = await WebBilling(rig, FakeSubscriptionPaymentService.Succeeds("int_1")).Cancel(U);

    result.FailureOrDefault().Should().BeOfType<SubscriptionSourceConflictException>();
    rig.Row.CancelAtPeriodEnd.Should().BeFalse();
  }

  [Fact]
  public async Task StoreCheckout_IsBlockedByAWebPlan_ButAStorePlanMayChangePlanInItsOwnStore()
  {
    var webRig = new Rig(WebRow());
    (await webRig.Svc.StartCheckout(U, "ultimate", SubscriptionSource.Apple)).FailureOrDefault()
      .Should().BeOfType<SubscriptionSourceConflictException>();

    var storeRig = new Rig();
    storeRig.Store("pro", Sub());
    await storeRig.Svc.Sync(U);
    (await storeRig.Svc.StartCheckout(U, "ultimate", SubscriptionSource.Apple)).IsSuccess().Should().BeTrue();
    (await storeRig.Svc.StartCheckout(U, "ultimate", SubscriptionSource.Google)).FailureOrDefault()
      .Should().BeOfType<SubscriptionSourceConflictException>();
  }

  [Fact]
  public async Task AskToBuy_BlocksForADay_ThenStopsBlocking()
  {
    var rig = new Rig();
    var attempt = (await rig.Svc.StartCheckout(U, "pro", SubscriptionSource.Apple)).Get();

    var pending = (await rig.Svc.UpdateCheckout(U, attempt.Id, pending: true)).Get();

    pending.Record.Status.Should().Be(CheckoutStatus.Pending);
    pending.Record.Until.Should().BeCloseTo(DateTime.UtcNow.AddHours(24), TimeSpan.FromMinutes(1));
    pending.Live(DateTime.UtcNow.AddHours(23)).Should().BeTrue();
    pending.Live(DateTime.UtcNow.AddHours(25)).Should().BeFalse();
    (await rig.Svc.StartCheckout(U, "pro", SubscriptionSource.Apple)).FailureOrDefault()
      .Should().BeOfType<SubscriptionSourceConflictException>();
  }

  [Fact]
  public async Task UpdateCheckout_OfAnotherUsersAttempt_IsNotFound()
  {
    var rig = new Rig();
    var attempt = (await rig.Svc.StartCheckout("someone-else", "pro", SubscriptionSource.Apple)).Get();

    (await rig.Svc.UpdateCheckout(U, attempt.Id, pending: true)).FailureOrDefault()
      .Should().BeOfType<Domain.Exceptions.NotFoundException>();
  }

  // --- Renewal job --------------------------------------------------------------------------------

  [Fact]
  public async Task RenewalJob_NeverChargesOrLapsesAStoreRow()
  {
    var rig = new Rig();
    rig.Store("pro", Sub(expiresInDays: 1));
    await rig.Svc.Sync(U);
    // Due by zinc's clock, as if RevenueCat's renewal hadn't arrived yet.
    var due = rig.Row with { PeriodEnd = Now.AddDays(-1) };
    await rig.Repo.Upsert(due);
    var payment = FakeSubscriptionPaymentService.Succeeds("int_1");

    await WebBilling(rig, payment).ProcessRenewals(DateTime.UtcNow.AddDays(30), 10);

    payment.ChargeCalls.Should().BeEmpty();
    rig.Row.Should().BeEquivalentTo(due);
  }

  private static SubscriptionManagementService WebBilling(Rig rig, FakeSubscriptionPaymentService payment) =>
    new(rig.Repo, FakePlanProvider.Default(), payment, new RecordingEmailNotifier(), rig.Effects(), rig.Checkouts,
      NullLogger<SubscriptionManagementService>.Instance);
}
