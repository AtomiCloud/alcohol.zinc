using CSharp_Result;

namespace Domain.Subscription;

// Domain port over the plan catalog. The App layer implements this over
// SubscriptionOption config so the Domain stays config-agnostic (same layering
// as IFreezePolicy).
public interface ISubscriptionPlanProvider
{
  // Fails with InvalidSubscriptionTierException for an unknown tier.
  Result<SubscriptionPlan> GetPlan(string tier);

  // The paid tier a store product sells (pro_monthly -> pro); null when no tier sells it.
  string? TierForStoreProduct(string productId);
}
