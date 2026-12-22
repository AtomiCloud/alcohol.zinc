using System.ComponentModel.DataAnnotations;

namespace App.StartUp.Options;

// Subscription tier catalog + renewal worker settings — the single source of
// truth for tiers, caps and prices. Keep in sync with the public pricing page
// (alcohol.argon src/lib/billing/pricing.ts + Pricing.tsx).
public class SubscriptionOption
{
  public const string Key = "Subscription";

  // Master switch for the background renewal worker. Off by default so renewals
  // only run where deliberately enabled per landscape.
  public bool RenewalEnabled { get; set; } = false;

  // Days after PeriodEnd during which a failed renewal keeps paid entitlements
  // and is retried daily, before the subscription is cancelled to free.
  [Range(1, 90)] public int GracePeriodDays { get; set; } = 7;

  [Required] public Dictionary<string, SubscriptionTierOption> Tiers { get; set; } = [];
}

public class SubscriptionTierOption
{
  [Range(0, long.MaxValue)] public long PriceCents { get; set; }

  [Required] public string Currency { get; set; } = "USD";

  [Range(0, int.MaxValue)] public int HabitsMax { get; set; }

  // Challenges at once, separate from personal habits.
  [Range(0, int.MaxValue)] public int ChallengesMax { get; set; }

  [Range(0, int.MaxValue)] public int SkipsMonthly { get; set; }

  [Range(0, int.MaxValue)] public int VacationWindowsYearly { get; set; }

  // Longest single vacation in days, counting both its start and end day.
  [Range(0, int.MaxValue)] public int VacationMaxDays { get; set; }

  [Range(0, int.MaxValue)] public int FreezeBase { get; set; }

  // starter-weekly-v1: the hard freeze cap, which is also the one-time starter allowance (0, 3 or 5).
  [Range(0, 5)] public int FreezeStarter { get; set; }

  // The proofs and stakes this plan runs, by feature key (proof.strava, stake.money, ...). A habit
  // keeps a setup the plan lacks, but it is suspended until the user is on a plan that has it.
  public List<string> Features { get; set; } = [];

  // The Apple and Google product that sells this tier (RevenueCat entitlement = tier key). Null for
  // Free. Store prices are set in the store consoles to match PriceCents.
  public string? StoreProductId { get; set; }

  // Google Play base plan of StoreProductId.
  public string? StoreBasePlanId { get; set; }
}
