using Domain.Protection;
using Domain.Vacation;
using Microsoft.Extensions.Logging;
using NodaMoney;

namespace Domain.Subscription;

// What a plan change does beyond the plan row, shared by web billing and store sync: the history
// entry, freezes, habits over the new limit and vacations Free can't have. Every step is best
// effort: the plan change stands either way, and each step is safe to repeat.
public class SubscriptionEffects(
  IFreezeCapService freezeCap,
  IVacationService vacations,
  Habit.IHabitPauseService habitPause,
  ISubscriptionEventRepository events,
  ILogger<SubscriptionEffects> logger
)
{
  // Appends to the user's subscription history. Best effort: the change it records stands either way.
  public async Task Log(string userId, string type, DateTime atUtc, string? fromTier, string? toTier,
    Money? amount = null, string? intentId = null, string? chargeKey = null)
  {
    try
    {
      var created = await events.Create(userId, new SubscriptionEventRecord
      {
        Type = type, FromTier = fromTier, ToTier = toTier, Amount = amount, IntentId = intentId,
        ChargeKey = chargeKey, OccurredAtUtc = atUtc
      });
      if (!created.IsSuccess())
        logger.LogError(created.FailureOrDefault(), "Recording subscription event {Type} failed for {UserId}", type,
          userId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Recording subscription event {Type} threw for {UserId}", type, userId);
    }
  }

  // After a tier drop, pause the habits beyond the new limit (the user's saved choice, then the
  // oldest stay). Best effort: the plan change stands either way; the user can pause habits later.
  public async Task FitHabits(string userId)
  {
    try
    {
      var fitted = await habitPause.FitToPlan(userId);
      if (!fitted.IsSuccess())
        logger.LogError(fitted.FailureOrDefault(), "Pausing habits over the limit failed for {UserId}", userId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Pausing habits over the limit threw for {UserId}", userId);
    }
  }

  // The plan ended: free has no vacations, so the ones not started yet are cancelled. Best
  // effort like the freeze reconcile: the cancellation stands either way, and it is safe to repeat.
  public async Task DropToFree(string userId)
  {
    await this.ReconcileFreezes(userId);
    await this.FitHabits(userId);
    var cancelled = await vacations.CancelUnstarted(userId);
    if (!cancelled.IsSuccess())
      logger.LogWarning(cancelled.FailureOrDefault(),
        "Cancelling unstarted vacations failed for {UserId} after the plan ended", userId);
    else if (cancelled.Get() > 0)
      logger.LogInformation("Cancelled {Count} unstarted vacation(s) for {UserId} after the plan ended",
        cancelled.Get(), userId);
  }

  // Best effort: the purchase stands either way; balance reads, spends and the weekly worker
  // reconcile the same grant idempotently.
  public async Task GrantFreezes(string userId, bool newPurchase)
  {
    try
    {
      var granted = newPurchase ? await freezeCap.OnPaidPurchase(userId) : await freezeCap.Reconcile(userId);
      if (!granted.IsSuccess())
        logger.LogWarning(granted.FailureOrDefault(),
          "Freeze grant failed for {UserId} after activation; read, spend and the worker retry it", userId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Freeze grant threw for {UserId} after activation; read, spend and the worker retry it",
        userId);
    }
  }

  // After a tier drop, cut banked freezes to the new cap. Best effort: the renewal stands
  // either way, and spending or reading freezes reconciles again.
  public async Task ReconcileFreezes(string userId)
  {
    var reconciled = await freezeCap.Reconcile(userId);
    if (!reconciled.IsSuccess())
      logger.LogWarning(reconciled.FailureOrDefault(),
        "Freeze reconcile failed for {UserId} after a tier drop; spend and read reconcile later", userId);
  }
}
