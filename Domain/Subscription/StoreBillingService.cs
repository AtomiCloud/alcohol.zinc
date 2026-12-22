using CSharp_Result;
using Microsoft.Extensions.Logging;

namespace Domain.Subscription;

// How long zinc holds a checkout reservation and waits for a pending store payment.
public interface IStoreBillingPolicy
{
  // A Started attempt blocks a second source this long.
  TimeSpan Reservation { get; }

  // How long a pending store payment blocks a second purchase: Apple Ask to Buy 24 hours.
  TimeSpan PendingWait(SubscriptionSource source);
}

public interface IStoreBillingService
{
  // Re-reads the user's store plan from RevenueCat and saves it. The REST state is the truth, so a
  // duplicate or late webhook changes nothing; hint only adds what an event alone knows. Null when
  // the user has no plan row.
  Task<Result<UserSubscriptionPrincipal?>> Sync(string userId, StoreEventHint? hint = null);

  // Reserves a purchase for the account before the store or web checkout opens. Fails with
  // SubscriptionSourceConflictException while another source bills the user or has a purchase in
  // flight. A store plan may change plan within its own store.
  Task<Result<SubscriptionCheckoutPrincipal>> StartCheckout(string userId, string tier, SubscriptionSource source);

  // pending: the store reported a pending payment. closed: cancelled, failed or dismissed.
  Task<Result<SubscriptionCheckoutPrincipal>> UpdateCheckout(string userId, Guid attemptId, bool pending);
}

public class StoreBillingService(
  ISubscriptionRepository repo,
  ISubscriptionPlanProvider plans,
  IStoreCustomerApi api,
  ISubscriptionCheckoutRepository checkouts,
  ISubscriptionConflictRepository conflicts,
  IStoreBillingPolicy policy,
  SubscriptionEffects effects,
  ILogger<StoreBillingService> logger
) : IStoreBillingService
{
  public async Task<Result<UserSubscriptionPrincipal?>> Sync(string userId, StoreEventHint? hint = null)
  {
    if (!api.Enabled) return new StoreUnavailableException();

    var existingRes = await repo.GetByUserId(userId);
    if (!existingRes.IsSuccess()) return existingRes.FailureOrDefault()!;
    var existing = existingRes.Get();
    var testStoreAs = await this.TestStoreSource(userId, existing);
    if (!testStoreAs.IsSuccess()) return testStoreAs.FailureOrDefault()!;
    var customerRes = await api.Get(userId, testStoreAs.Get());
    if (!customerRes.IsSuccess()) return customerRes.FailureOrDefault()!;

    var now = DateTime.UtcNow;
    var customer = customerRes.Get();
    var all = StoreState.All(customer, plans, now);
    // Our row may be behind the store: a store that no longer bills the user doesn't hold anything.
    var holder = EffectiveSubscription.Holder(existing, plans, now) is { } h
                 && (h == SubscriptionSource.Web || all.Any(o => o.Source == h && o.Holds))
      ? h
      : (SubscriptionSource?)null;
    var snap = StoreState.From(customer, plans, now, holder);

    // One paid source at a time. Any other one that slipped through (the web, or the other store) is
    // kept apart for support; the plan that counts is never switched or cancelled here.
    var holding = holder ?? snap?.Source;
    foreach (var other in all.Where(o => o.Holds && o.Source != holding))
    {
      var flagged = await this.Flag(userId, other, other == snap ? hint : null, holding);
      if (!flagged.IsSuccess()) return flagged.FailureOrDefault()!;
    }
    if (holder == SubscriptionSource.Web) return existing;

    if (snap == null)
    {
      // RevenueCat holds no store plan for the user. A store row it once had (moved to another app
      // user, or deleted from RevenueCat) no longer grants anything.
      if (existing == null || existing.Record.Source == SubscriptionSource.Web
                           || existing.Record.Status == SubscriptionStatus.Cancelled)
        return existing;
      return await this.Save(existing, existing.Record with
      {
        Status = SubscriptionStatus.Cancelled, BillingRetry = false, PauseAt = null, ResumeAt = null,
        EndReason = SubscriptionEndReasons.Revoked, NextTier = null, KeepHabitIds = null
      }, now);
    }

    // An ended store plan never replaces a web row's history.
    if (existing?.Record.Source == SubscriptionSource.Web && !snap.Holds) return existing;

    var prior = existing?.Record.Source == snap.Source ? existing.Record : null;
    var fresh = hint != null && (prior?.StoreEventAt == null || hint.OccurredAt > prior.StoreEventAt);

    string? nextTier = null;
    if (snap.AutoRenew && snap.HasAccess)
    {
      var changeTo = fresh && hint!.Type == "PRODUCT_CHANGE" && hint.NewProductId != null
        ? plans.TierForStoreProduct(hint.NewProductId)
        : prior?.Tier == snap.Tier ? prior.NextTier : null;
      if (changeTo != null && changeTo != snap.Tier
                           && plans.GetPlan(changeTo) is var p && p.IsSuccess()
                           && p.Get().Price.Amount < plans.GetPlan(snap.Tier).Get().Price.Amount)
        nextTier = changeTo;
    }

    var endReason = snap.EndReason;
    if (fresh && endReason is SubscriptionEndReasons.Expired or SubscriptionEndReasons.Billing
              && hint!.Type == "EXPIRATION" && hint.ExpirationReason is "DEVELOPER_INITIATED" or "CUSTOMER_SUPPORT")
      endReason = SubscriptionEndReasons.Revoked;
    else if (!fresh && prior?.EndReason == SubscriptionEndReasons.Revoked && endReason != null
             && endReason != SubscriptionEndReasons.Refunded)
      endReason = SubscriptionEndReasons.Revoked;

    var dropping = nextTier != null || !snap.AutoRenew;
    var record = new UserSubscriptionRecord
    {
      UserId = userId,
      Source = snap.Source,
      StoreTransactionId = (fresh ? hint!.OriginalTransactionId : null) ?? prior?.StoreTransactionId
        ?? hint?.OriginalTransactionId ?? snap.TransactionId,
      StoreProductId = snap.ProductId,
      StoreEventAt = fresh ? hint!.OccurredAt : prior?.StoreEventAt,
      GraceEndsAt = snap.GraceEndsAt,
      BillingRetry = snap.BillingRetry,
      PauseAt = snap.PauseAt,
      ResumeAt = snap.ResumeAt,
      EndReason = endReason,
      Tier = snap.Tier,
      Status = snap.Status,
      PeriodStart = snap.PeriodStart,
      PeriodEnd = snap.PeriodEnd,
      CancelAtPeriodEnd = !snap.AutoRenew,
      NextTier = nextTier,
      // The habits chosen to keep apply while the same drop is still coming.
      KeepHabitIds = dropping && prior?.Tier == snap.Tier && (prior.NextTier != null || prior.CancelAtPeriodEnd)
        ? prior.KeepHabitIds
        : null
    };

    return await this.Save(existing, record, now);
  }

  // A Test Store purchase keeps the store of the user's store row, or else of the checkout that
  // bought it (the app's platform). Google when neither says.
  private async Task<Result<SubscriptionSource>> TestStoreSource(string userId, UserSubscriptionPrincipal? existing)
  {
    if (!api.TestStore) return SubscriptionSource.Google;
    if (existing?.Record.Source is SubscriptionSource.Apple or SubscriptionSource.Google)
      return existing.Record.Source;
    var open = await checkouts.GetOpen(userId);
    if (!open.IsSuccess()) return open.FailureOrDefault()!;
    return open.Get()?.Record.Source is SubscriptionSource.Apple or SubscriptionSource.Google
      ? open.Get()!.Record.Source
      : SubscriptionSource.Google;
  }

  private async Task<Result<Unit>> Flag(string userId, StoreSnapshot other, StoreEventHint? hint,
    SubscriptionSource? holder)
  {
    var txn = hint?.OriginalTransactionId ?? other.TransactionId ?? $"{other.ProductId}@{other.PeriodStart:O}";
    var created = await conflicts.Create(userId, new SubscriptionConflictRecord
    {
      Source = other.Source, TransactionId = txn, OccurredAt = DateTime.UtcNow, Resolved = false
    });
    if (!created.IsSuccess()) return created.FailureOrDefault()!;
    if (created.Get())
      logger.LogWarning("Second paid source {Source} for {UserId} while {Holder} holds the plan; flagged for support",
        other.Source, userId, holder);
    return new Unit();
  }

  // Saves the store state, then records what changed and applies its side effects.
  private async Task<Result<UserSubscriptionPrincipal?>> Save(UserSubscriptionPrincipal? existing,
    UserSubscriptionRecord record, DateTime now)
  {
    var saved = await repo.Upsert(record);
    if (!saved.IsSuccess()) return saved.FailureOrDefault()!;

    var userId = record.UserId;
    var before = existing?.Record.Source == record.Source ? EffectiveSubscription.Resolve(existing, plans, now) : null;
    var after = EffectiveSubscription.Resolve(saved.Get(), plans, now);
    var prev = existing?.Record.Source == record.Source ? existing.Record : null;
    const string free = SubscriptionService.FreeTier;

    if (before == null && after != null)
    {
      var recovered = prev is { BillingRetry: true } && prev.Tier == record.Tier;
      await effects.Log(userId, recovered ? SubscriptionEventTypes.GraceRecovered : SubscriptionEventTypes.Subscribed,
        now, recovered ? record.Tier : free, record.Tier);
      await effects.GrantFreezes(userId, newPurchase: !recovered);
      var completed = await checkouts.CompleteOpen(userId);
      if (!completed.IsSuccess())
        logger.LogWarning(completed.FailureOrDefault(), "Closing checkout attempts failed for {UserId}", userId);
    }
    else if (before != null && after == null)
    {
      var type = record.BillingRetry ? SubscriptionEventTypes.PaymentFailed
        : record.EndReason switch
        {
          SubscriptionEndReasons.Refunded => SubscriptionEventTypes.Refunded,
          SubscriptionEndReasons.Revoked => SubscriptionEventTypes.Revoked,
          SubscriptionEndReasons.Paused => SubscriptionEventTypes.Paused,
          SubscriptionEndReasons.Billing => SubscriptionEventTypes.Lapsed,
          _ => SubscriptionEventTypes.Cancelled
        };
      await effects.Log(userId, type, now, before.Record.Tier, free);
      await effects.DropToFree(userId);
    }
    else if (before != null && after != null)
    {
      var from = before.Record;
      if (from.Tier != record.Tier)
      {
        var up = plans.GetPlan(record.Tier).Get().Price.Amount > plans.GetPlan(from.Tier).Get().Price.Amount;
        await effects.Log(userId, up ? SubscriptionEventTypes.Upgraded : SubscriptionEventTypes.DowngradeApplied, now,
          from.Tier, record.Tier);
        if (up) await effects.GrantFreezes(userId, newPurchase: false);
        else
        {
          await effects.ReconcileFreezes(userId);
          await effects.FitHabits(userId);
        }
      }
      else if (from.Status == SubscriptionStatus.Active && record.Status == SubscriptionStatus.Grace)
        await effects.Log(userId, SubscriptionEventTypes.PaymentFailed, now, from.Tier, record.Tier);
      else if (record.PeriodEnd > from.PeriodEnd)
        await effects.Log(userId,
          from.Status == SubscriptionStatus.Grace ? SubscriptionEventTypes.GraceRecovered : SubscriptionEventTypes.Renewed,
          now, from.Tier, record.Tier);

      if (!from.CancelAtPeriodEnd && record.CancelAtPeriodEnd)
        await effects.Log(userId, SubscriptionEventTypes.CancelScheduled, now, record.Tier, free);
      else if (from.CancelAtPeriodEnd && !record.CancelAtPeriodEnd || from.NextTier != null && record.NextTier == null
               && from.Tier == record.Tier)
        await effects.Log(userId, SubscriptionEventTypes.ChangeUndone, now, record.Tier, record.Tier);
      if (record.NextTier != null && record.NextTier != from.NextTier)
        await effects.Log(userId, SubscriptionEventTypes.DowngradeScheduled, now, record.Tier, record.NextTier);
    }

    return saved.Get();
  }

  public async Task<Result<SubscriptionCheckoutPrincipal>> StartCheckout(string userId, string tier,
    SubscriptionSource source)
  {
    if (tier == SubscriptionService.FreeTier) return new InvalidSubscriptionTierException(tier);
    var planRes = plans.GetPlan(tier);
    if (!planRes.IsSuccess()) return planRes.FailureOrDefault()!;

    var now = DateTime.UtcNow;
    var existingRes = await repo.GetByUserId(userId);
    if (!existingRes.IsSuccess()) return existingRes.FailureOrDefault()!;
    var holder = EffectiveSubscription.Holder(existingRes.Get(), plans, now);
    if (holder != null && (holder != source || source == SubscriptionSource.Web))
      return new SubscriptionSourceConflictException(holder.Value, source);

    var openRes = await checkouts.GetOpen(userId);
    if (!openRes.IsSuccess()) return openRes.FailureOrDefault()!;
    var open = openRes.Get();
    if (open != null && open.Live(now) && (open.Record.Source != source || open.Record.Status == CheckoutStatus.Pending))
      return new SubscriptionSourceConflictException(open.Record.Source, source);
    if (open != null)
    {
      var closed = await checkouts.Update(open.Id, open.Record with { Status = CheckoutStatus.Closed });
      if (!closed.IsSuccess()) return closed.FailureOrDefault()!;
    }

    return await checkouts.Create(userId, new SubscriptionCheckoutRecord
    {
      Source = source, Tier = tier, Status = CheckoutStatus.Started, Until = now + policy.Reservation
    });
  }

  public async Task<Result<SubscriptionCheckoutPrincipal>> UpdateCheckout(string userId, Guid attemptId, bool pending)
  {
    var attemptRes = await checkouts.Get(attemptId);
    if (!attemptRes.IsSuccess()) return attemptRes.FailureOrDefault()!;
    var attempt = attemptRes.Get();
    if (attempt == null || attempt.UserId != userId)
      return new Exceptions.NotFoundException("Checkout attempt not found", typeof(SubscriptionCheckoutPrincipal),
        attemptId.ToString());
    // A finished attempt stays finished; a repeat pending report keeps the first wait's end.
    if (attempt.Record.Status is CheckoutStatus.Completed or CheckoutStatus.Closed
        || pending && attempt.Record.Status == CheckoutStatus.Pending)
      return attempt;

    var record = pending && attempt.Record.Source != SubscriptionSource.Web
      ? attempt.Record with
      {
        Status = CheckoutStatus.Pending, Until = DateTime.UtcNow + policy.PendingWait(attempt.Record.Source)
      }
      : attempt.Record with { Status = CheckoutStatus.Closed };
    return await checkouts.Update(attemptId, record);
  }
}
