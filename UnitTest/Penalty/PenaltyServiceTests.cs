using CSharp_Result;
using Domain.Exceptions;
using Domain.Notification;
using Domain.Payment;
using Domain.Penalty;
using Microsoft.Extensions.Logging.Abstractions;
using NodaMoney;
using UnitTest.Notification;

namespace UnitTest.Penalty;

// Unit tests for the penalty drain status-transition matrix, amount math,
// ratio=0 skip, and service-level idempotency. Hand-rolled fakes are used
// (Moq is not referenced by this project) so the suite compiles against the
// real L1/L3/L4/L6 signatures without adding a new package dependency.
public class PenaltyServiceTests
{
  // ---------------------------------------------------------------------------
  // 1. Amount math: cents = StakeCents * RatioBasisPoints / 10_000 (exact, long)
  //    The L5 computation is replicated here in a tiny helper that mirrors
  //    HabitService step 6 / StreakRepository:232 so we lock down the math.
  // ---------------------------------------------------------------------------
  private static long PenaltyCents(int stakeCents, int ratioBasisPoints)
    => (long)stakeCents * ratioBasisPoints / 10_000L;

  private static PenaltyRecord? BuildPenalty(Guid executionId, string userId, Guid charityId,
    int stakeCents, string currency, int ratioBasisPoints)
  {
    var amountCents = PenaltyCents(stakeCents, ratioBasisPoints);
    if (amountCents <= 0) return null; // skip zero/negative penalties
    var amount = new Money(amountCents / 100m, Currency.FromCode(currency));
    return new PenaltyRecord
    {
      HabitExecutionId = executionId,
      UserId = userId,
      CharityId = charityId,
      Amount = amount,
      Status = PenaltyStatus.Pending,
      PaymentIntentId = null,
      Attempts = 0,
      LastError = null
    };
  }

  [Fact]
  public void AmountMath_StakeAndRatio_ProducesExactMoney()
  {
    // 1000 cents * 5000 bps / 10000 = 500 cents = 5.00
    var rec = BuildPenalty(Guid.NewGuid(), "u1", Guid.NewGuid(), 1000, "SGD", 5000);

    rec.Should().NotBeNull();
    rec!.Amount.Amount.Should().Be(5.00m);
    rec.Amount.Currency.Code.Should().Be("SGD");
  }

  [Fact]
  public void RatioZero_ProducesNoPenalty()
  {
    var rec = BuildPenalty(Guid.NewGuid(), "u1", Guid.NewGuid(), 1000, "SGD", 0);
    rec.Should().BeNull();
  }

  [Fact]
  public void StakeZero_ProducesNoPenalty()
  {
    var rec = BuildPenalty(Guid.NewGuid(), "u1", Guid.NewGuid(), 0, "SGD", 5000);
    rec.Should().BeNull();
  }

  // ---------------------------------------------------------------------------
  // 3 + 4. Status-transition matrix + idempotency
  // ---------------------------------------------------------------------------

  private static PenaltyPrincipal Pending(int attempts = 0, Money? amount = null)
    => new()
    {
      Id = Guid.NewGuid(),
      CreatedAt = DateTime.UtcNow,
      UpdatedAt = DateTime.UtcNow,
      Record = new PenaltyRecord
      {
        HabitExecutionId = Guid.NewGuid(),
        UserId = "user-1",
        CharityId = Guid.NewGuid(),
        Amount = amount ?? new Money(5.00m, Currency.FromCode("SGD")),
        Status = PenaltyStatus.Pending,
        PaymentIntentId = null,
        Attempts = attempts,
        LastError = null
      }
    };

  private static PenaltyService Build(
    FakePenaltyRepository repo, FakePaymentService payment, IEmailNotifier? notifier = null)
    => new(repo, payment, notifier ?? new RecordingEmailNotifier(), NullLogger<PenaltyService>.Instance);

  [Fact]
  public async Task Succeeded_MarksChargedOnce_AndCounts()
  {
    var pending = Pending();
    var repo = new FakePenaltyRepository(pending);
    var payment = FakePaymentService.Succeeds("pi_123");
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    ((int)res).Should().Be(1);
    repo.MarkChargedCalls.Should().ContainSingle();
    repo.MarkChargedCalls[0].Should().Be((pending.Id, "pi_123"));
    repo.MarkPendingCalls.Should().BeEmpty();
    repo.MarkFailedCalls.Should().BeEmpty();
    repo.MarkSkippedCalls.Should().BeEmpty();
    repo.BumpCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task RequiresAction_BelowMax_MarksPending_NotCharged()
  {
    var pending = Pending(attempts: 0);
    var repo = new FakePenaltyRepository(pending);
    var payment = FakePaymentService.WithStatus("pi_act", "REQUIRES_CUSTOMER_ACTION");
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    ((int)res).Should().Be(0); // stays Pending => did not leave Pending this run
    repo.MarkPendingCalls.Should().ContainSingle();
    repo.MarkPendingCalls[0].Should().Be((pending.Id, "pi_act", 1));
    repo.MarkChargedCalls.Should().BeEmpty();
    repo.MarkFailedCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task RequiresAction_AtMax_MarksFailed()
  {
    // attempts=4, maxAttempts=5 => attempts+1 == 5 >= 5 => Failed
    var pending = Pending(attempts: 4);
    var repo = new FakePenaltyRepository(pending);
    var payment = FakePaymentService.WithStatus("pi_act", "REQUIRES_PAYMENT_METHOD");
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    ((int)res).Should().Be(1);
    repo.MarkFailedCalls.Should().ContainSingle();
    repo.MarkFailedCalls[0].Id.Should().Be(pending.Id);
    repo.MarkPendingCalls.Should().BeEmpty();
    repo.MarkChargedCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task NoConsent_NotFoundException_MarksSkipped()
  {
    var pending = Pending();
    var repo = new FakePenaltyRepository(pending);
    var payment = FakePaymentService.Fails(
      new NotFoundException("No verified payment consent", typeof(PaymentCustomer), "user-1"));
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    ((int)res).Should().Be(1);
    repo.MarkSkippedCalls.Should().ContainSingle();
    repo.MarkSkippedCalls[0].Should().Be(pending.Id);
    repo.BumpCalls.Should().BeEmpty();
    repo.MarkFailedCalls.Should().BeEmpty();
    repo.MarkChargedCalls.Should().BeEmpty();
  }

  [Theory]
  [InlineData(true, false)]
  [InlineData(false, true)]
  [InlineData(true, true)]
  public async Task Detached_NoUserOrNoExecution_MarksSkipped_NeverCharges(bool noUser, bool noExecution)
  {
    // Account deletion detaches penalties (UserId/HabitExecutionId -> NULL) to keep the ledger.
    // Such a penalty must never be charged: it is closed as Skipped without calling the gateway.
    var p = Pending();
    var detached = p with
    {
      Record = p.Record with
      {
        UserId = noUser ? null : p.Record.UserId,
        HabitExecutionId = noExecution ? null : p.Record.HabitExecutionId
      }
    };
    var repo = new FakePenaltyRepository(detached);
    var payment = FakePaymentService.Succeeds("pi_must_not_happen");
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    ((int)res).Should().Be(1);
    payment.ChargeCalls.Should().BeEmpty("a detached penalty must never reach the payment gateway");
    repo.MarkSkippedCalls.Should().ContainSingle().Which.Should().Be(detached.Id);
    repo.MarkChargedCalls.Should().BeEmpty();
    repo.BumpCalls.Should().BeEmpty();
    repo.MarkFailedCalls.Should().BeEmpty();
  }
  private static PenaltyPrincipal DetachedWithIntent(int attempts = 1)
  {
    var p = Pending(attempts);
    return p with { Record = p.Record with { UserId = null, HabitExecutionId = null, PaymentIntentId = "pi_earlier" } };
  }

  private static Result<PaymentIntentResult> IntentWithStatus(string status) => new PaymentIntentResult
  {
    Id = "pi_earlier", Status = status, Amount = 5m, Currency = "SGD", CustomerId = "cus_fake", MerchantOrderId = "mo_fake"
  };

  [Fact]
  public async Task Detached_IntentSucceededAtProvider_RecordsChargeOnce_WithoutCharging()
  {
    // The earlier attempt settled but the worker never recorded it: look it up, record Charged.
    var p = DetachedWithIntent();
    var repo = new FakePenaltyRepository(p);
    var payment = FakePaymentService.Succeeds("pi_must_not_happen").WithRetrieve(_ => IntentWithStatus("SUCCEEDED"));
    var notifier = new RecordingEmailNotifier();
    var svc = Build(repo, payment, notifier);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    ((int)res).Should().Be(1);
    payment.ChargeCalls.Should().BeEmpty("a detached penalty is never charged");
    payment.RetrieveCalls.Should().Equal("pi_earlier");
    repo.MarkChargedCalls.Should().ContainSingle().Which.Should().Be((p.Id, "pi_earlier"));
    repo.MarkSkippedCalls.Should().BeEmpty();
    notifier.PenaltyCharged.Should().BeEmpty("there is no user to email");
  }

  [Theory]
  [InlineData("CANCELLED")]
  public async Task Detached_IntentDefinitivelyUnpaid_MarksSkipped_WithoutCharging(string status)
  {
    var p = DetachedWithIntent();
    var repo = new FakePenaltyRepository(p);
    var payment = FakePaymentService.Succeeds("pi_must_not_happen").WithRetrieve(_ => IntentWithStatus(status));
    var svc = Build(repo, payment);

    ((int)await svc.ProcessPending(batchSize: 10, maxAttempts: 5)).Should().Be(1);

    payment.ChargeCalls.Should().BeEmpty();
    repo.MarkSkippedCalls.Should().ContainSingle().Which.Should().Be(p.Id);
    repo.MarkChargedCalls.Should().BeEmpty();
  }

  [Theory]
  [InlineData("REQUIRES_PAYMENT_METHOD")] // still confirmable
  [InlineData("REQUIRES_CUSTOMER_ACTION")]
  [InlineData("PENDING")]
  [InlineData(null)] // lookup error
  public async Task Detached_IntentUnsettledOrLookupFails_RetriesThenFailsForReconciliation(string? status)
  {
    Result<PaymentIntentResult> Answer(string _) => status == null ? new Exception("gateway 503") : IntentWithStatus(status);

    // Below max attempts: released for a later drain (Bump), never charged, never Skipped.
    var below = DetachedWithIntent(attempts: 1);
    var repo1 = new FakePenaltyRepository(below);
    var pay1 = FakePaymentService.Succeeds("pi_must_not_happen").WithRetrieve(Answer);
    ((int)await Build(repo1, pay1).ProcessPending(batchSize: 10, maxAttempts: 5)).Should().Be(0);
    pay1.ChargeCalls.Should().BeEmpty();
    repo1.BumpCalls.Should().ContainSingle();
    repo1.MarkSkippedCalls.Should().BeEmpty();
    repo1.MarkFailedCalls.Should().BeEmpty();

    // At max attempts: Failed with a reconcile note, no email.
    var atMax = DetachedWithIntent(attempts: 4);
    var repo2 = new FakePenaltyRepository(atMax);
    var pay2 = FakePaymentService.Succeeds("pi_must_not_happen").WithRetrieve(Answer);
    var notifier = new RecordingEmailNotifier();
    ((int)await Build(repo2, pay2, notifier).ProcessPending(batchSize: 10, maxAttempts: 5)).Should().Be(1);
    pay2.ChargeCalls.Should().BeEmpty();
    repo2.MarkFailedCalls.Should().ContainSingle().Which.Id.Should().Be(atMax.Id);
    repo2.MarkSkippedCalls.Should().BeEmpty();
    notifier.PenaltyFailed.Should().BeEmpty();
  }

  [Fact]
  public async Task TransientError_BelowMax_Bumps()
  {
    var pending = Pending(attempts: 0);
    var repo = new FakePenaltyRepository(pending);
    var payment = FakePaymentService.Fails(new Exception("gateway timeout"));
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    ((int)res).Should().Be(0); // stays Pending
    repo.BumpCalls.Should().ContainSingle();
    repo.BumpCalls[0].Id.Should().Be(pending.Id);
    repo.MarkFailedCalls.Should().BeEmpty();
    repo.MarkSkippedCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task EmailMatrix_ChargedEmailsOnce_RetriesAndSkipsStaySilent()
  {
    // Terminal transitions email exactly once; non-terminal ones never do.
    var notifier = new RecordingEmailNotifier();
    var charged = Pending();
    var repo = new FakePenaltyRepository(charged);
    var svc = Build(repo, FakePaymentService.Succeeds("pi_1"), notifier);
    await svc.ProcessPending(batchSize: 10, maxAttempts: 5);
    notifier.PenaltyCharged.Should().ContainSingle()
      .Which.Should().Be((charged.Record.UserId!, charged.Record.Amount, charged.Record.CharityId));
    notifier.PenaltyFailed.Should().BeEmpty();

    // Retry (below max) -> silent.
    notifier = new RecordingEmailNotifier();
    svc = Build(new FakePenaltyRepository(Pending(attempts: 0)),
      FakePaymentService.WithStatus("pi_2", "REQUIRES_CUSTOMER_ACTION"), notifier);
    await svc.ProcessPending(batchSize: 10, maxAttempts: 5);
    notifier.PenaltyCharged.Should().BeEmpty();
    notifier.PenaltyFailed.Should().BeEmpty();

    // Max attempts -> exactly one failure email.
    notifier = new RecordingEmailNotifier();
    svc = Build(new FakePenaltyRepository(Pending(attempts: 4)),
      FakePaymentService.WithStatus("pi_3", "REQUIRES_PAYMENT_METHOD"), notifier);
    await svc.ProcessPending(batchSize: 10, maxAttempts: 5);
    notifier.PenaltyFailed.Should().ContainSingle();
    notifier.PenaltyCharged.Should().BeEmpty();

    // No consent (skip) -> silent.
    notifier = new RecordingEmailNotifier();
    svc = Build(new FakePenaltyRepository(Pending()),
      FakePaymentService.Fails(new NotFoundException("no consent", typeof(PaymentCustomer), "user-1")), notifier);
    await svc.ProcessPending(batchSize: 10, maxAttempts: 5);
    notifier.PenaltyCharged.Should().BeEmpty();
    notifier.PenaltyFailed.Should().BeEmpty();
  }

  [Fact]
  public async Task ThrowingNotifier_DoesNotChangeChargeOutcome()
  {
    // The notifier contract says it never throws; if it ever does, the drain's
    // isolation must still record the money outcome correctly.
    var pending = Pending();
    var repo = new FakePenaltyRepository(pending);
    var svc = Build(repo, FakePaymentService.Succeeds("pi_ok"), new ThrowingEmailNotifier());

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    repo.MarkChargedCalls.Should().ContainSingle().Which.Should().Be((pending.Id, "pi_ok"));
  }

  [Fact]
  public async Task ProcessOneThrows_IsolatedToThatPenalty_BatchKeepsDraining()
  {
    // Regression: an unhandled throw on one penalty (e.g. a malformed gateway response) must
    // NOT abort the whole batch and strand the rest. The throwing row is recorded (bumped);
    // the next row still charges.
    var p1 = Pending();
    var p2 = Pending();
    var repo = new FakePenaltyRepository(p1, p2);
    var payment = FakePaymentService.ThrowsOnFirstThenSucceeds(new Exception("malformed response"), "pi_ok");
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();                                       // pass did NOT crash
    repo.BumpCalls.Should().ContainSingle().Which.Id.Should().Be(p1.Id);     // p1 throw -> recorded
    repo.MarkChargedCalls.Should().ContainSingle().Which.Should().Be((p2.Id, "pi_ok")); // p2 still charged
  }

  [Fact]
  public async Task ProcessOneThrows_OnTheLastAttempt_FailsAndEmails()
  {
    var p1 = Pending(attempts: 4);
    var repo = new FakePenaltyRepository(p1);
    var payment = FakePaymentService.ThrowsOnFirstThenSucceeds(new Exception("malformed response"), "pi_ok");
    var notifier = new RecordingEmailNotifier();
    var svc = Build(repo, payment, notifier);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    repo.MarkFailedCalls.Should().ContainSingle().Which.Id.Should().Be(p1.Id);
    notifier.PenaltyFailed.Should().ContainSingle().Which.UserId.Should().Be("user-1");
  }

  [Fact]
  public async Task ConfirmFailsAfterCreate_PersistsIntentId_SoRetryDoesNotRecreate()
  {
    // Regression (Airwallex duplicate_request): create-intent succeeded but the follow-up
    // confirm failed. The intent id MUST be persisted (SetIntentId) so the next attempt
    // reconciles the EXISTING intent instead of re-creating with the same request_id.
    var pending = Pending(attempts: 0);
    var repo = new FakePenaltyRepository(pending);
    var payment = FakePaymentService.CreatesThenFails("pi_created", new Exception("confirm 400"));
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    // Intent id saved even though the overall charge failed.
    repo.SetIntentIdCalls.Should().ContainSingle();
    repo.SetIntentIdCalls[0].Should().Be((pending.Id, "pi_created"));
    // Confirm failed transiently (below max) -> bumped for retry, not charged/failed.
    repo.BumpCalls.Should().ContainSingle();
    repo.MarkChargedCalls.Should().BeEmpty();
    repo.MarkFailedCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task TransientError_AtMax_MarksFailed()
  {
    var pending = Pending(attempts: 4); // attempts+1 == 5 >= 5
    var repo = new FakePenaltyRepository(pending);
    var payment = FakePaymentService.Fails(new Exception("gateway timeout"));
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    ((int)res).Should().Be(1);
    repo.MarkFailedCalls.Should().ContainSingle();
    repo.BumpCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task Idempotency_Succeeded_ChargesExactlyOncePerPendingRow()
  {
    var p1 = Pending();
    var p2 = Pending();
    var repo = new FakePenaltyRepository(p1, p2);
    var payment = FakePaymentService.Succeeds("pi_x");
    var svc = Build(repo, payment);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    ((int)res).Should().Be(2);
    repo.MarkChargedCalls.Should().HaveCount(2);
    repo.MarkChargedCalls.Select(c => c.Id).Should().BeEquivalentTo(new[] { p1.Id, p2.Id });
    // Each row charged exactly once.
    repo.MarkChargedCalls.Select(c => c.Id).Distinct().Should().HaveCount(2);
  }

  // A decommission that lands while a charge is in flight puts the penalty on hold, and SetIntentId
  // refuses before the intent is confirmed. The drain must leave the row alone: no confirm result is
  // acted on, no retry, no failure and no "payment failed" email, even on the last attempt.
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task HeldMidCharge_IsLeftOnHold_NoRetryNoFailureNoEmail(bool repositoryThrows)
  {
    var pending = Pending(attempts: 4); // last attempt: any failure here would mark it Failed
    var held = new PenaltyHeldException(pending.Id);
    var repo = new FakePenaltyRepository(pending)
    {
      SetIntentIdThrows = repositoryThrows ? held : null,
      SetIntentIdReturns = repositoryThrows ? null : held,
    };
    var payment = FakePaymentService.CreatesThenFails("pi_created", new Exception("confirm must not be reached"));
    var notifier = new RecordingEmailNotifier();
    var svc = Build(repo, payment, notifier);

    var res = await svc.ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    ((int)res).Should().Be(1, "the row is settled for this pass: it is on hold");
    repo.SetIntentIdCalls.Should().ContainSingle();
    repo.BumpCalls.Should().BeEmpty();
    repo.MarkFailedCalls.Should().BeEmpty();
    repo.MarkPendingCalls.Should().BeEmpty();
    repo.MarkChargedCalls.Should().BeEmpty();
    repo.MarkSkippedCalls.Should().BeEmpty();
    notifier.PenaltyFailed.Should().BeEmpty();
  }

  // The last attempt fails, but the row became final meanwhile (put on hold by a charity decommission):
  // MarkFailed reports it marked nothing, so the user must not get a "payment failed" email.
  [Theory]
  [InlineData(true)]  // the charge call failed
  [InlineData(false)] // the charge call returned an unsettled intent
  public async Task LastAttemptFails_ButRowWasAlreadyFinal_NoFailureEmail(bool chargeErrors)
  {
    var pending = Pending(attempts: 4);
    var repo = new FakePenaltyRepository(pending) { MarkFailedMarks = false };
    var payment = chargeErrors
      ? FakePaymentService.Fails(new Exception("gateway timeout"))
      : FakePaymentService.WithStatus("pi_x", "REQUIRES_PAYMENT_METHOD");
    var notifier = new RecordingEmailNotifier();

    var res = await Build(repo, payment, notifier).ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    repo.MarkFailedCalls.Should().ContainSingle();
    notifier.PenaltyFailed.Should().BeEmpty();
  }

  private static PenaltyPrincipal HeldWithIntent(int checks = 0) => Pending() with
  {
    Record = Pending().Record with
    {
      Status = PenaltyStatus.Held, PaymentIntentId = "pi_held", Attempts = checks,
    },
  };

  // A held charge with a payment intent is only LOOKED UP, never confirmed: money the provider says was
  // taken is recorded as Charged (and the user is told it was charged); anything else stays Held.
  [Theory]
  [InlineData("SUCCEEDED", true)]
  [InlineData("REQUIRES_CUSTOMER_ACTION", false)]
  [InlineData("CANCELLED", false)]
  public async Task HeldWithIntent_IsLookedUp_NeverCharged(string status, bool taken)
  {
    var held = HeldWithIntent();
    var repo = new FakePenaltyRepository { HeldToReconcile = [held] };
    var payment = FakePaymentService.Succeeds("pi_unused").WithRetrieve(id => new PaymentIntentResult
    {
      Id = id, Status = status, Amount = 5m, Currency = "SGD", CustomerId = "c", MerchantOrderId = "m",
    });
    var notifier = new RecordingEmailNotifier();

    var res = await Build(repo, payment, notifier).ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    payment.RetrieveCalls.Should().Equal("pi_held");
    payment.ChargeCalls.Should().BeEmpty("a held charge is never charged or confirmed");
    if (taken)
    {
      repo.MarkChargedCalls.Should().ContainSingle().Which.Should().Be((held.Id, "pi_held"));
      repo.NoteHeldCheckCalls.Should().BeEmpty();
      notifier.PenaltyCharged.Should().ContainSingle();
    }
    else
    {
      repo.MarkChargedCalls.Should().BeEmpty();
      repo.NoteHeldCheckCalls.Should().ContainSingle().Which.Note.Should().Contain(status);
      notifier.PenaltyCharged.Should().BeEmpty();
    }
  }

  [Fact]
  public async Task HeldWithIntent_LastCheck_LeavesANoteToReconcile()
  {
    var held = HeldWithIntent(checks: 4);
    var repo = new FakePenaltyRepository { HeldToReconcile = [held] };
    var payment = FakePaymentService.Succeeds("pi_unused").WithRetrieve(_ => new Exception("provider down"));

    (await Build(repo, payment).ProcessPending(batchSize: 10, maxAttempts: 5)).IsSuccess().Should().BeTrue();

    repo.NoteHeldCheckCalls.Should().ContainSingle().Which.Note.Should().Contain("reconcile with the payment provider");
    repo.MarkChargedCalls.Should().BeEmpty();
  }

  // A retry of a charge whose payment intent already exists: the row is put on hold (charity
  // decommissioned) while the provider look-up runs. The check right before the confirm stops it.
  [Fact]
  public async Task RetryOfExistingIntent_HeldBeforeConfirm_IsLeftOnHold()
  {
    var pending = Pending(attempts: 4) with { Record = Pending(attempts: 4).Record with { PaymentIntentId = "pi_old" } };
    var repo = new FakePenaltyRepository(pending) { HeldBeforeConfirm = true };
    var payment = FakePaymentService.Succeeds("pi_old");
    var notifier = new RecordingEmailNotifier();

    var res = await Build(repo, payment, notifier).ProcessPending(batchSize: 10, maxAttempts: 5);

    res.IsSuccess().Should().BeTrue();
    repo.EnsureChargeableCalls.Should().Be(1);
    repo.MarkChargedCalls.Should().BeEmpty();
    repo.BumpCalls.Should().BeEmpty();
    repo.MarkFailedCalls.Should().BeEmpty();
    repo.MarkPendingCalls.Should().BeEmpty();
    notifier.PenaltyCharged.Should().BeEmpty();
    notifier.PenaltyFailed.Should().BeEmpty();
  }

  // Another worker already recorded the charge: no second "charged" email.
  [Fact]
  public async Task AlreadyCharged_ByAnotherWorker_NoSecondChargedEmail()
  {
    var repo = new FakePenaltyRepository(Pending()) { MarkChargedCharges = false };
    var notifier = new RecordingEmailNotifier();

    var res = await Build(repo, FakePaymentService.Succeeds("pi_ok"), notifier).ProcessPending(10, 5);

    res.IsSuccess().Should().BeTrue();
    repo.MarkChargedCalls.Should().ContainSingle();
    notifier.PenaltyCharged.Should().BeEmpty();
  }

  [Fact]
  public async Task HeldWithIntent_SettledBySomeoneElse_NoSecondChargedEmail()
  {
    var repo = new FakePenaltyRepository { HeldToReconcile = [HeldWithIntent()], MarkChargedCharges = false };
    var payment = FakePaymentService.Succeeds("pi_unused").WithRetrieve(id => new PaymentIntentResult
    {
      Id = id, Status = "SUCCEEDED", Amount = 5m, Currency = "SGD", CustomerId = "c", MerchantOrderId = "m",
    });
    var notifier = new RecordingEmailNotifier();

    (await Build(repo, payment, notifier).ProcessPending(10, 5)).IsSuccess().Should().BeTrue();

    repo.MarkChargedCalls.Should().ContainSingle();
    notifier.PenaltyCharged.Should().BeEmpty();
  }

  [Fact]
  public async Task HeldWithIntent_LookupThrows_StillUsesUpACheck()
  {
    var repo = new FakePenaltyRepository { HeldToReconcile = [HeldWithIntent()] };
    var payment = FakePaymentService.Succeeds("pi_unused").WithRetrieve(_ => throw new TimeoutException("slow"));

    (await Build(repo, payment).ProcessPending(10, 5)).IsSuccess().Should().BeTrue();

    repo.NoteHeldCheckCalls.Should().ContainSingle().Which.Note.Should().Contain("slow");
    repo.MarkChargedCalls.Should().BeEmpty();
  }

  // An HTTP client timeout surfaces as TaskCanceledException wrapping a TimeoutException. For a held
  // look-up that is a failed look-up (one check used), not a shutdown that aborts the drain.
  [Fact]
  public async Task HeldWithIntent_LookupTimesOut_IsAFailedCheck_NotAnAbort()
  {
    var queued = Pending();
    var repo = new FakePenaltyRepository(queued) { HeldToReconcile = [HeldWithIntent()] };
    var payment = FakePaymentService.Succeeds("pi_ok")
      .WithRetrieve(_ => throw new TaskCanceledException("timed out", new TimeoutException("100s")));

    var res = await Build(repo, payment).ProcessPending(10, 5);

    res.IsSuccess().Should().BeTrue();
    repo.NoteHeldCheckCalls.Should().ContainSingle();
    repo.MarkChargedCalls.Should().ContainSingle("the normal drain still ran").Which.Id.Should().Be(queued.Id);
  }
}
