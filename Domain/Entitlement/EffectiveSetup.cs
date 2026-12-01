using CSharp_Result;
using Domain.Proof;
using Domain.Subscription;

namespace Domain.Entitlement;

// A habit's stored setup (its proof binding, its stakes) is never deleted or disabled when the
// plan drops. What runs is the stored setup filtered by the plan's features: a proof or stake the
// plan lacks is suspended, and comes back by itself on an upgrade. Check in runs on every plan.
public interface IEffectiveSetup
{
  // The plan the user's stored subscription gives at atUtc (now by default).
  Task<Result<SubscriptionPlan>> PlanAt(string userId, DateTime? atUtc = null);

  // A tier saved when a day settled, so a stake follows the plan of the day the habit was due.
  // No tier (saved before this existed) or one no longer configured: the plan now.
  Task<Result<SubscriptionPlan>> PlanOf(string userId, string? tier);

  // An unknown plugin never runs; an always-bound one (Check in) always does.
  bool ProofRuns(SubscriptionPlan plan, string pluginKey);
}

public class EffectiveSetup(
  ISubscriptionRepository subscriptions,
  ISubscriptionPlanProvider plans,
  IProofPluginRegistry proofs
) : IEffectiveSetup
{
  public Task<Result<SubscriptionPlan>> PlanAt(string userId, DateTime? atUtc = null)
  {
    var at = atUtc ?? DateTime.UtcNow;
    return subscriptions.GetByUserId(userId)
      .Then(sub => plans.GetPlan(EffectiveSubscription.Resolve(sub, plans, at)?.Record.Tier
                                 ?? SubscriptionService.FreeTier));
  }

  public Task<Result<SubscriptionPlan>> PlanOf(string userId, string? tier)
  {
    if (tier != null && plans.GetPlan(tier) is var saved && saved.IsSuccess())
      return Task.FromResult(saved);
    return this.PlanAt(userId);
  }

  public bool ProofRuns(SubscriptionPlan plan, string pluginKey) =>
    proofs.Get(pluginKey)?.Manifest is { } m && (m.AlwaysBound || plan.Allows(m.Feature));
}
