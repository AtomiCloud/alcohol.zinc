namespace App.Modules.Subscription.API.V1;

public record SubscribeReq(
  string Tier
);

public record ChangeTierReq(
  string Tier
);

// The habits to keep active when the scheduled downgrade or cancel lands.
public record KeepHabitsReq(
  List<Guid> HabitIds
);

public record KeepHabitsRes(
  List<Guid> HabitIds
);

// What dropping to Tier does to the user's live habits, oldest first.
public record DowngradePreviewRes(
  string Tier,
  int? HabitsMax, // null when unlimited
  List<DowngradeHabitRes> Habits
);

public record DowngradeHabitRes(
  Guid HabitId,
  string Task,
  bool Keep,               // stays active (the saved choice, then the oldest); otherwise it is paused
  int CurrentStreak,       // lost when the habit is paused
  string? SuspendedProof   // its proof the new plan doesn't run ("strava"); it falls back to Check in
);

public record SubscriptionCtaRes(
  string Variant,
  string Tier
);

// One tier of the public plan catalog. habitsMax is null when unlimited.
public record PlanRes(
  string Key,
  long PriceCents,
  string Currency,
  int? HabitsMax,
  bool HabitsUnlimited,
  int SkipsMonthly,
  int VacationWindowsYearly,
  int FreezeBase,
  int VacationMaxDays, // longest single vacation in days, both ends included
  string? FreezePolicy, // "starter-weekly-v1" once active (freezeBase is then the 0/3/5 hard cap); null before
  List<string> Features // gated proofs and stakes the plan runs: "proof.strava", "stake.money", "stake.friends"
);

public record SubscriptionRes(
  string UserId,
  string Tier,
  string Status,
  string? PeriodStart,
  string? PeriodEnd,
  bool CancelAtPeriodEnd,
  string? NextTier
);
