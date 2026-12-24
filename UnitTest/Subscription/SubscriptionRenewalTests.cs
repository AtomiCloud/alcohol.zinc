using Domain.Notification;
using Domain.Payment;
using Domain.Subscription;
using Microsoft.Extensions.Logging.Abstractions;
using NodaMoney;
using UnitTest.Notification;

namespace UnitTest.Subscription;

// Renewal state machine: roll / grace / grace-expiry / cancel-at-period-end /
// scheduled downgrade / cross-period idempotency (R3).
public class SubscriptionRenewalTests
{
  private static readonly DateTime Now = new(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc);

  private static SubscriptionManagementService Svc(
    FakeSubscriptionRepository repo,
    FakeSubscriptionPaymentService payment,
    IEmailNotifier? notifier = null,
    RecordingFreezeCapService? freezeCap = null,
    RecordingVacationService? vacations = null,
    RecordingHabitPauseService? habits = null,
    RecordingSubscriptionEventRepository? events = null)
    => new(repo, FakePlanProvider.Default(), payment,
      notifier ?? new RecordingEmailNotifier(),
      new SubscriptionEffects(freezeCap ?? new RecordingFreezeCapService(repo),
        vacations ?? new RecordingVacationService(repo), habits ?? new RecordingHabitPauseService(repo),
        events ?? new RecordingSubscriptionEventRepository(), NullLogger<SubscriptionEffects>.Instance),
      new FakeCheckoutRepository(),
      NullLogger<SubscriptionManagementService>.Instance);

  private static UserSubscriptionPrincipal DueRow(
    string userId, string tier, SubscriptionStatus status, DateTime periodEnd,
    bool cancelAtPeriodEnd = false, string? nextTier = null, string? intentId = null,
    string? chargeKey = null)
    => new()
    {
      Id = Guid.NewGuid(),
      Record = new UserSubscriptionRecord
      {
        UserId = userId,
        Tier = tier,
        Status = status,
        PeriodStart = periodEnd.AddMonths(-1),
        PeriodEnd = periodEnd,
        CancelAtPeriodEnd = cancelAtPeriodEnd,
        NextTier = nextTier,
        LastChargeIntentId = intentId,
        LastChargeKey = chargeKey
      },
      CreatedAt = periodEnd.AddMonths(-1),
      UpdatedAt = periodEnd.AddMonths(-1)
    };

  [Fact]
  public async Task Renewal_DueActive_ChargesAndRollsPeriod()
  {
    var periodEnd = Now.AddDays(-1);
    var repo = new FakeSubscriptionRepository(DueRow("u1", "pro", SubscriptionStatus.Active, periodEnd));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    ((int)res).Should().Be(1);
    var row = repo.Row("u1")!;
    row.Record.Status.Should().Be(SubscriptionStatus.Active);
    row.Record.PeriodStart.Should().Be(periodEnd, "the new period starts where the old one ended");
    row.Record.PeriodEnd.Should().Be(periodEnd.AddMonths(1));
    row.Record.LastChargeIntentId.Should().BeNull("R3: a settled renewal must clear the intent id");
    payment.ChargeCalls.Should().ContainSingle();
    payment.ChargeCalls[0].IdempotencyKey.Should().Be($"sub-u1-pro-ren-{periodEnd:yyyyMMdd}");
    payment.ChargeCalls[0].Purpose.Should().Be(ConsentPurpose.Subscription);
  }

  // Found on pichu: a period ending on the day the user subscribed reused the subscribe
  // request id. Airwallex rejected it as a duplicate and a paid plan went into grace.
  [Fact]
  public async Task Renewal_NeverReusesTheSubscribeKeyOfTheSameDay()
  {
    var subscribePayment = FakeSubscriptionPaymentService.Succeeds("int_s");
    (await Svc(new FakeSubscriptionRepository(), subscribePayment).Subscribe("u1", "pro"))
      .IsSuccess().Should().BeTrue();
    var subscribeKey = subscribePayment.ChargeCalls.Single().IdempotencyKey;

    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, DateTime.UtcNow.Date));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r");

    await Svc(repo, payment).ProcessRenewals(DateTime.UtcNow, 100);

    payment.ChargeCalls.Single().IdempotencyKey.Should().NotBe(subscribeKey);
  }

  // Each way a period ends writes one history row, with the charge when one was made.
  [Fact]
  public async Task Renewal_WritesOneHistoryRowPerOutcome()
  {
    var due = Now.AddDays(-1);
    var graceEnd = Now.AddDays(-3);
    var repo = new FakeSubscriptionRepository(
      DueRow("renew", "pro", SubscriptionStatus.Active, due),
      DueRow("down", "ultimate", SubscriptionStatus.Active, due, nextTier: "pro"),
      DueRow("recover", "ultimate", SubscriptionStatus.Grace, graceEnd,
        intentId: "int_prev", chargeKey: $"sub-recover-ultimate-ren-{graceEnd:yyyyMMdd}"),
      DueRow("cancel", "pro", SubscriptionStatus.Active, due, cancelAtPeriodEnd: true),
      DueRow("lapse", "ultimate", SubscriptionStatus.Grace, Now.AddDays(-10)));
    var events = new RecordingSubscriptionEventRepository();

    await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_ok"), events: events).ProcessRenewals(Now, 100);

    var byUser = events.Events.ToDictionary(e => e.UserId, e => e.Record);
    byUser.Should().HaveCount(5, "one row per subscription");
    byUser["renew"].Should().BeEquivalentTo(new
    {
      Type = SubscriptionEventTypes.Renewed, FromTier = "pro", ToTier = "pro", IntentId = "int_ok",
      ChargeKey = $"sub-renew-pro-ren-{due:yyyyMMdd}", OccurredAtUtc = Now
    });
    byUser["renew"].Amount!.Value.Amount.Should().Be(4.99m);
    byUser["down"].Should().BeEquivalentTo(new
      { Type = SubscriptionEventTypes.DowngradeApplied, FromTier = "ultimate", ToTier = "pro" });
    byUser["down"].Amount!.Value.Amount.Should().Be(4.99m, "the new plan's price is charged");
    byUser["recover"].Should().BeEquivalentTo(new
    {
      Type = SubscriptionEventTypes.GraceRecovered, IntentId = "int_ok",
      ChargeKey = $"sub-recover-ultimate-ren-{graceEnd:yyyyMMdd}"
    });
    byUser["cancel"].Should().BeEquivalentTo(new
      { Type = SubscriptionEventTypes.Cancelled, FromTier = "pro", ToTier = "free", Amount = (Money?)null });
    byUser["lapse"].Should().BeEquivalentTo(new
      { Type = SubscriptionEventTypes.Lapsed, FromTier = "ultimate", ToTier = "free", Amount = (Money?)null });
  }

  // A failed renewal is recorded once, when grace starts; failed grace-day retries add nothing.
  [Fact]
  public async Task Renewal_FailedCharge_IsRecordedOnceWhenGraceStarts()
  {
    var due = Now.AddDays(-1);
    var repo = new FakeSubscriptionRepository(
      DueRow("first", "pro", SubscriptionStatus.Active, due),
      DueRow("retry", "pro", SubscriptionStatus.Grace, Now.AddDays(-3)));
    var events = new RecordingSubscriptionEventRepository();

    await Svc(repo, FakeSubscriptionPaymentService.WithStatus("int_bad", "REQUIRES_PAYMENT_METHOD"), events: events)
      .ProcessRenewals(Now, 100);

    var row = events.Events.Should().ContainSingle().Subject;
    row.UserId.Should().Be("first");
    row.Record.Should().BeEquivalentTo(new
    {
      Type = SubscriptionEventTypes.PaymentFailed, FromTier = "pro", ToTier = "pro", IntentId = "int_bad",
      ChargeKey = $"sub-first-pro-ren-{due:yyyyMMdd}"
    });
  }

  [Fact]
  public async Task Renewal_NotDue_NoCharge()
  {
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, Now.AddDays(10)));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task Renewal_ChargeFails_EntersGraceKeepingTier()
  {
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, Now.AddDays(-1)));
    var payment = FakeSubscriptionPaymentService.WithStatus("int_r1", "REQUIRES_PAYMENT_METHOD");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    var row = repo.Row("u1")!;
    row.Record.Status.Should().Be(SubscriptionStatus.Grace);
    row.Record.Tier.Should().Be("pro", "grace retains paid entitlements during the retry window");
  }

  [Fact]
  public async Task Renewal_GraceWithStoredIntent_ReconcilesItFirst()
  {
    // "Charge succeeded but the response was lost" recovery: the stored intent
    // reconciles as SUCCEEDED and the period rolls without a second charge.
    var periodEnd = Now.AddDays(-3); // inside the 7-day grace window
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Grace, periodEnd,
        intentId: "int_prev", chargeKey: $"sub-u1-pro-ren-{periodEnd:yyyyMMdd}"));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_prev");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().ContainSingle("a reconciled success must not trigger a fresh charge");
    payment.ChargeCalls[0].ExistingIntentId.Should().Be("int_prev",
      "an in-flight intent from a previous attempt must be reconciled, not re-created");
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Active);
  }

  [Fact]
  public async Task Renewal_ForeignTierIntent_IsNeverReconciled()
  {
    // A crashed upgrade left an ultimate ($15) intent on an Active pro row.
    // The pro renewal must NOT confirm it — that would charge the wrong amount.
    var periodEnd = Now.AddDays(-1);
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, periodEnd,
        intentId: "int_ult", chargeKey: $"sub-u1-ultimate-{Now.AddDays(-2):yyyyMMdd}"));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_fresh");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().ContainSingle();
    payment.ChargeCalls[0].ExistingIntentId.Should().BeNull(
      "an intent from another tier's charge key must be ignored, not confirmed");
    payment.ChargeCalls[0].IdempotencyKey.Should().Be($"sub-u1-pro-ren-{periodEnd:yyyyMMdd}");
    payment.ChargeCalls[0].Amount.Amount.Should().Be(4.99m, "the renewal charges the pro price");
  }

  [Fact]
  public async Task Renewal_InconclusiveReconcile_DoesNotMintASecondIntent()
  {
    // The stored intent's status is unknown (gateway error): a fresh attempt
    // beside an intent that may later settle would charge the period twice.
    // The pass must give up and retry tomorrow.
    var periodEnd = Now.AddDays(-3);
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Grace, periodEnd,
        intentId: "int_limbo", chargeKey: $"sub-u1-pro-ren-{periodEnd:yyyyMMdd}"));
    var payment = FakeSubscriptionPaymentService.Fails(new Exception("airwallex 5xx"));

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().ContainSingle("no fresh intent may be minted while the old one is in limbo");
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Grace);
    repo.Row("u1")!.Record.LastChargeIntentId.Should().Be("int_limbo",
      "the limbo intent must stay recorded for tomorrow's reconcile");
  }

  [Fact]
  public async Task Renewal_PendingReconcileStatus_DoesNotMintASecondIntent()
  {
    // A reconcile that returns a status which may still settle asynchronously
    // (e.g. PENDING) must also wait — only definitive declines get a fresh intent.
    var periodEnd = Now.AddDays(-3);
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Grace, periodEnd,
        intentId: "int_pending", chargeKey: $"sub-u1-pro-ren-{periodEnd:yyyyMMdd}"));
    var payment = FakeSubscriptionPaymentService.WithStatus("int_pending", "PENDING");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().ContainSingle();
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Grace);
  }

  [Fact]
  public async Task Renewal_ReleasesLeaseAfterProcessing()
  {
    var periodEnd = Now.AddDays(-1);
    var repo = new FakeSubscriptionRepository(DueRow("u1", "pro", SubscriptionStatus.Active, periodEnd));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");

    await Svc(repo, payment).ProcessRenewals(Now, 100);

    repo.Row("u1")!.Record.RenewingUntil.Should().BeNull("the lease must be released after the pass");
    repo.Calls.Should().Contain("TryClaimRenewal");
    repo.Calls.Should().Contain("ReleaseRenewal");
  }

  [Fact]
  public async Task Renewal_GraceRetry_MintsFreshDailyIntentSoTheCardIsActuallyRetried()
  {
    // Airwallex dedupes a declined intent's confirm request_id, so re-confirming
    // it can only replay the decline. A grace-day retry must therefore mint a
    // NEW intent under a day-scoped key or the card never gets a real retry.
    var periodEnd = Now.AddDays(-3);
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Grace, periodEnd,
        intentId: "int_declined", chargeKey: $"sub-u1-pro-ren-{periodEnd:yyyyMMdd}"));
    var payment = FakeSubscriptionPaymentService.WithStatus("int_new", "REQUIRES_PAYMENT_METHOD");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().HaveCount(2, "reconcile the old intent, then attempt fresh");
    payment.ChargeCalls[0].ExistingIntentId.Should().Be("int_declined");
    payment.ChargeCalls[1].ExistingIntentId.Should().BeNull("the fresh attempt must mint a new intent");
    payment.ChargeCalls[1].IdempotencyKey.Should().Be($"sub-u1-pro-ren-{periodEnd:yyyyMMdd}-r{Now:yyyyMMdd}",
      "each grace day gets its own key so the create isn't deduped to the dead intent");
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Grace, "still unpaid");
  }

  [Fact]
  public async Task Renewal_GraceExpired_CancelsToFree()
  {
    var periodEnd = Now.AddDays(-10); // past the 7-day grace window
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Grace, periodEnd));
    var payment = FakeSubscriptionPaymentService.Fails(new Exception("still declined"));
    var freezeCap = new RecordingFreezeCapService(repo);
    var vacations = new RecordingVacationService(repo);
    var habits = new RecordingHabitPauseService(repo);

    var res = await Svc(repo, payment, freezeCap: freezeCap, vacations: vacations, habits: habits)
      .ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    ((int)res).Should().Be(1);
    vacations.CancelCalls.Should().ContainSingle("free has no vacations").Which.UserId.Should().Be("u1");
    vacations.CancelCalls[0].RowAtCall!.Status.Should().Be(SubscriptionStatus.Cancelled);
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Cancelled);
    payment.ChargeCalls.Should().BeEmpty("a lapsed grace must not be charged");
    freezeCap.Calls.Should().ContainSingle().Which.UserId.Should().Be("u1");
    freezeCap.Calls[0].RowAtCall!.Status.Should().Be(SubscriptionStatus.Cancelled,
      "freezes are cut against the free cap, after the cancel");
    habits.FitCalls.Should().ContainSingle().Which.RowAtCall!.Status.Should().Be(SubscriptionStatus.Cancelled,
      "habits are fitted to the free limit, after the cancel");
  }

  // An Active row the worker never reached within grace (it was off, as on every landscape
  // before pichu turned it on) has already ended for the user. Charging it would bill a period
  // that is still in the past after the roll, so every daily pass would charge again.
  [Fact]
  public async Task Renewal_ActivePastGrace_EndsToFreeWithoutCharge()
  {
    var periodEnd = Now.AddDays(-40);
    var repo = new FakeSubscriptionRepository(DueRow("u1", "pro", SubscriptionStatus.Active, periodEnd));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");
    var notifier = new RecordingEmailNotifier();
    var freezeCap = new RecordingFreezeCapService(repo);

    var res = await Svc(repo, payment, notifier, freezeCap).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().BeEmpty("a plan that already ended must not be charged");
    var row = repo.Row("u1")!;
    row.Record.Status.Should().Be(SubscriptionStatus.Cancelled);
    row.Record.PeriodEnd.Should().Be(periodEnd);
    freezeCap.Calls.Should().ContainSingle("freezes are cut to the free cap");
  }

  // Control: inside the grace window an Active row is still charged and rolled forward.
  [Fact]
  public async Task Renewal_ActiveLateButInsideGrace_StillCharges()
  {
    var periodEnd = Now.AddDays(-6);
    var repo = new FakeSubscriptionRepository(DueRow("u1", "pro", SubscriptionStatus.Active, periodEnd));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    payment.ChargeCalls.Should().ContainSingle();
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Active);
    repo.Row("u1")!.Record.PeriodEnd.Should().Be(periodEnd.AddMonths(1));
  }

  [Fact]
  public async Task Renewal_CancelAtPeriodEnd_CancelsWithoutCharge()
  {
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, Now.AddDays(-1), cancelAtPeriodEnd: true));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");
    var freezeCap = new RecordingFreezeCapService(repo);
    var vacations = new RecordingVacationService(repo);
    var habits = new RecordingHabitPauseService(repo);

    var res = await Svc(repo, payment, freezeCap: freezeCap, vacations: vacations, habits: habits)
      .ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    habits.FitCalls.Should().ContainSingle().Which.RowAtCall!.Status.Should().Be(SubscriptionStatus.Cancelled);
    vacations.CancelCalls.Should().ContainSingle("free has no vacations").Which.UserId.Should().Be("u1");
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Cancelled);
    payment.ChargeCalls.Should().BeEmpty();
    freezeCap.Calls.Should().ContainSingle().Which.UserId.Should().Be("u1");
    freezeCap.Calls[0].RowAtCall!.Status.Should().Be(SubscriptionStatus.Cancelled);
  }

  [Fact]
  public async Task Renewal_ScheduledDowngrade_AppliedAtRoll()
  {
    var periodEnd = Now.AddDays(-1);
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "ultimate", SubscriptionStatus.Active, periodEnd, nextTier: "pro"));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");
    var freezeCap = new RecordingFreezeCapService(repo);
    var vacations = new RecordingVacationService(repo);
    var habits = new RecordingHabitPauseService(repo);

    var res = await Svc(repo, payment, freezeCap: freezeCap, vacations: vacations, habits: habits)
      .ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    habits.FitCalls.Should().ContainSingle().Which.RowAtCall!.Tier.Should().Be("pro",
      "habits are fitted to the new tier's limit, after the roll");
    var row = repo.Row("u1")!;
    row.Record.Tier.Should().Be("pro");
    row.Record.NextTier.Should().BeNull();
    payment.ChargeCalls.Should().ContainSingle();
    payment.ChargeCalls[0].Amount.Amount.Should().Be(4.99m, "the downgraded tier's price is charged");
    freezeCap.Calls.Should().ContainSingle().Which.UserId.Should().Be("u1");
    freezeCap.Calls[0].RowAtCall!.Tier.Should().Be("pro", "freezes are cut against the new tier's cap");
    vacations.CancelCalls.Should().BeEmpty("pro still has vacations; only a drop to free cancels them");
  }

  [Fact]
  public async Task Renewal_SameTier_DoesNotReconcile()
  {
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, Now.AddDays(-1)));
    var freezeCap = new RecordingFreezeCapService(repo);
    var habits = new RecordingHabitPauseService(repo);

    var res = await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_r1"), freezeCap: freezeCap,
        habits: habits)
      .ProcessRenewals(Now, 100);

    ((int)res).Should().Be(1);
    repo.Row("u1")!.Record.PeriodEnd.Should().BeAfter(Now, "the period rolled");
    freezeCap.Calls.Should().BeEmpty("the cap did not change");
    habits.FitCalls.Should().BeEmpty("the habit limit did not change");
  }

  [Fact]
  public async Task Renewal_ReconcileFails_RenewalStillSucceeds()
  {
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, Now.AddDays(-1), cancelAtPeriodEnd: true),
      DueRow("u2", "ultimate", SubscriptionStatus.Active, Now.AddDays(-1), nextTier: "pro"));
    var freezeCap = new RecordingFreezeCapService(repo) { Fails = new Exception("streak lookup failed") };

    var res = await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_r1"), freezeCap: freezeCap)
      .ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    ((int)res).Should().Be(2, "both renewals count although the freeze cut failed");
    repo.Row("u1")!.Record.Status.Should().Be(SubscriptionStatus.Cancelled);
    repo.Row("u2")!.Record.Tier.Should().Be("pro");
    freezeCap.Calls.Select(c => c.UserId).Should().BeEquivalentTo(["u1", "u2"]);
  }

  [Fact]
  public async Task Renewal_R3_ConsecutivePeriods_SecondRenewalActuallyCharges()
  {
    var firstPeriodEnd = Now.AddDays(-1);
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, firstPeriodEnd));
    var payment1 = FakeSubscriptionPaymentService.Succeeds("int_p1");
    await Svc(repo, payment1).ProcessRenewals(Now, 100);
    repo.Row("u1")!.Record.LastChargeIntentId.Should().BeNull();

    // One month later the next renewal is due.
    var nextNow = Now.AddMonths(1).AddDays(1);
    var payment2 = FakeSubscriptionPaymentService.Succeeds("int_p2");
    var res = await Svc(repo, payment2).ProcessRenewals(nextNow, 100);

    res.IsSuccess().Should().BeTrue();
    payment2.ChargeCalls.Should().ContainSingle();
    payment2.ChargeCalls[0].ExistingIntentId.Should().BeNull(
      "R3: last period's settled intent must never be reconciled as this period's payment");
    payment2.ChargeCalls[0].IdempotencyKey.Should().Be(
      $"sub-u1-pro-ren-{firstPeriodEnd.AddMonths(1):yyyyMMdd}",
      "each period gets a distinct idempotency key");
  }

  [Fact]
  public async Task Renewal_OneRowThrows_OthersStillProcessed()
  {
    // u1's row has an unknown tier -> plan lookup fails; u2 must still renew.
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "nonexistent", SubscriptionStatus.Active, Now.AddDays(-1)),
      DueRow("u2", "pro", SubscriptionStatus.Active, Now.AddDays(-1)));
    var payment = FakeSubscriptionPaymentService.Succeeds("int_r1");

    var res = await Svc(repo, payment).ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue();
    ((int)res).Should().Be(1);
    repo.Row("u2")!.Record.PeriodEnd.Should().BeAfter(Now, "u2 renewed despite u1's failure");
  }

  [Fact]
  public async Task EmailMatrix_RollEmailsReceipt_GraceEntryEmailsFailure_RetriesStaySilent()
  {
    // Successful roll -> exactly one receipt.
    var periodEnd = Now.AddDays(-1);
    var notifier = new RecordingEmailNotifier();
    var repo = new FakeSubscriptionRepository(DueRow("u1", "pro", SubscriptionStatus.Active, periodEnd));
    await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_r1"), notifier).ProcessRenewals(Now, 100);
    notifier.SubscriptionRenewed.Should().ContainSingle()
      .Which.Should().Be(("u1", "pro", periodEnd.AddMonths(1)));
    notifier.SubscriptionPaymentFailed.Should().BeEmpty();

    // Active -> Grace transition -> exactly one failure email, with the grace deadline.
    notifier = new RecordingEmailNotifier();
    repo = new FakeSubscriptionRepository(DueRow("u2", "pro", SubscriptionStatus.Active, periodEnd));
    await Svc(repo, FakeSubscriptionPaymentService.WithStatus("int_r2", "REQUIRES_PAYMENT_METHOD"), notifier)
      .ProcessRenewals(Now, 100);
    notifier.SubscriptionPaymentFailed.Should().ContainSingle()
      .Which.Should().Be(("u2", "pro", new Money(4.99m, Currency.FromCode("USD")), periodEnd.AddDays(7)));
    notifier.SubscriptionRenewed.Should().BeEmpty();

    // Already-Grace daily retry failing again -> silent (no email spam).
    notifier = new RecordingEmailNotifier();
    repo = new FakeSubscriptionRepository(DueRow("u3", "pro", SubscriptionStatus.Grace, Now.AddDays(-3)));
    await Svc(repo, FakeSubscriptionPaymentService.WithStatus("int_r3", "REQUIRES_PAYMENT_METHOD"), notifier)
      .ProcessRenewals(Now, 100);
    notifier.SubscriptionPaymentFailed.Should().BeEmpty();
    notifier.SubscriptionRenewed.Should().BeEmpty();
    notifier.SubscriptionEnded.Should().BeEmpty();
  }

  // A failed renewal with a downgrade due charged the new tier's price: the email says that one.
  [Fact]
  public async Task PaymentFailed_WithDowngradeDue_EmailsTheTierAndPriceCharged()
  {
    var notifier = new RecordingEmailNotifier();
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "ultimate", SubscriptionStatus.Active, Now.AddDays(-1), nextTier: "pro"));
    await Svc(repo, FakeSubscriptionPaymentService.WithStatus("int_d", "REQUIRES_PAYMENT_METHOD"), notifier)
      .ProcessRenewals(Now, 100);

    notifier.SubscriptionPaymentFailed.Should().ContainSingle();
    notifier.SubscriptionPaymentFailed[0].Tier.Should().Be("pro");
    notifier.SubscriptionPaymentFailed[0].Amount.Amount.Should().Be(4.99m);
  }

  // Two replicas read the same lapsed row; the second finds it already Cancelled and stays quiet.
  [Fact]
  public async Task GraceExpiry_CancelledByAnotherReplica_SendsNoSecondEnded()
  {
    var notifier = new RecordingEmailNotifier();
    var events = new RecordingSubscriptionEventRepository();
    var repo = new FakeSubscriptionRepository(DueRow("u1", "pro", SubscriptionStatus.Grace, Now.AddDays(-10)))
      { CancelledElsewhere = true };

    var res = await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_x"), notifier, events: events)
      .ProcessRenewals(Now, 100);

    ((int)res).Should().Be(0);
    notifier.SubscriptionEnded.Should().BeEmpty();
    events.Events.Should().BeEmpty();
  }

  [Fact]
  public async Task EmailMatrix_GraceExpiryEmailsEnded_ScheduledCancelStaysSilent()
  {
    // Grace window exhausted -> one "ended" email.
    var notifier = new RecordingEmailNotifier();
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Grace, Now.AddDays(-10)));
    await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_r1"), notifier).ProcessRenewals(Now, 100);
    notifier.SubscriptionEnded.Should().ContainSingle().Which.Should().Be(("u1", "pro"));
    notifier.SubscriptionRenewed.Should().BeEmpty();

    // Scheduled cancel taking effect at renewal -> silent: the confirmation
    // email was already sent when the user requested the cancel.
    notifier = new RecordingEmailNotifier();
    repo = new FakeSubscriptionRepository(
      DueRow("u2", "pro", SubscriptionStatus.Active, Now.AddDays(-1), cancelAtPeriodEnd: true));
    await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_r2"), notifier).ProcessRenewals(Now, 100);
    notifier.SubscriptionEnded.Should().BeEmpty();
    notifier.SubscriptionChanged.Should().BeEmpty();
    notifier.SubscriptionRenewed.Should().BeEmpty();
  }

  [Fact]
  public async Task ThrowingNotifier_DoesNotFailTheRenewalPass()
  {
    var repo = new FakeSubscriptionRepository(
      DueRow("u1", "pro", SubscriptionStatus.Active, Now.AddDays(-1)));

    var res = await Svc(repo, FakeSubscriptionPaymentService.Succeeds("int_r1"), new ThrowingEmailNotifier())
      .ProcessRenewals(Now, 100);

    res.IsSuccess().Should().BeTrue("email failures are isolated per row and never fail the drain");
    repo.Row("u1")!.Record.PeriodEnd.Should().BeAfter(Now, "the roll itself persisted before the email attempt");
  }
}
