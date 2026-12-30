using App.StartUp.Options;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Subscription;
using Microsoft.Extensions.Options;
using NodaMoney;

namespace App.Modules.Subscription;

// Plan catalog over SubscriptionOption config: the single source of truth for
// tiers, caps and prices. With money stakes switched off (Stakes:Enabled), no plan runs
// stake.money: the check dispatcher then skips the charity penalty for every miss.
public class SubscriptionPlanProvider(
  IOptionsMonitor<SubscriptionOption> options,
  IOptionsMonitor<StakeOption> stakes)
  : ISubscriptionPlanProvider
{
  public const string MoneyStake = "stake.money";

  public Result<SubscriptionPlan> GetPlan(string tier)
  {
    var opt = options.CurrentValue;
    if (!opt.Tiers.TryGetValue(tier, out var t))
      return new InvalidSubscriptionTierException(tier);

    // A misconfigured currency code must surface through the Result path, not
    // escape as an unhandled FormatException from Currency.FromCode.
    Currency currency;
    try
    {
      currency = Currency.FromCode(t.Currency);
    }
    catch (Exception e)
    {
      return new InvalidOperationException($"Invalid currency '{t.Currency}' for tier '{tier}'", e);
    }

    return new SubscriptionPlan
    {
      Tier = tier,
      Price = new Money(t.PriceCents / 100m, currency),
      Caps = new Dictionary<string, int>
      {
        [EntitlementKeys.HabitsMax] = t.HabitsMax,
        [EntitlementKeys.SkipsMonthly] = t.SkipsMonthly,
        [EntitlementKeys.VacationWindowsYearly] = t.VacationWindowsYearly,
        [EntitlementKeys.VacationMaxDays] = t.VacationMaxDays,
        [EntitlementKeys.FreezeBase] = t.FreezeBase,
        [Domain.Protection.FreezePolicies.StarterFreezesKey] = t.FreezeStarter
      },
      GracePeriodDays = opt.GracePeriodDays,
      Features = t.Features.Where(f => stakes.CurrentValue.Enabled || f != MoneyStake).ToHashSet()
    };
  }

  // Google may report the product with its base plan (pro_monthly:monthly).
  public string? TierForStoreProduct(string productId)
  {
    var bare = productId.Split(':')[0];
    return options.CurrentValue.Tiers
      .Where(t => t.Value.StoreProductId == bare)
      .Select(t => t.Key)
      .FirstOrDefault();
  }
}
