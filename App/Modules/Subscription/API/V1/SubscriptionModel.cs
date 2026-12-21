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

public record SubscriptionEventQuery(int? Limit, int? Skip);

// One change in the user's subscription history, newest first.
public record SubscriptionEventRes(
  Guid Id,
  string Type,          // subscribed | upgraded | renewed | downgrade_scheduled | downgrade_applied | cancel_scheduled
                        // | change_undone | payment_failed | grace_recovered | cancelled | lapsed
  string? FromTier,
  string? ToTier,
  string? Amount,       // "4.99" when a charge was made or attempted, else null
  string? Currency,
  string? IntentId,     // Airwallex payment intent
  string? ChargeKey,
  DateTime OccurredAt   // UTC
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
  List<string> Features, // gated proofs and stakes the plan runs: "proof.strava", "stake.money", "stake.friends"
  int ChallengesMax = 0  // challenges at once, separate from habits (free 2, pro 10, ultimate 50)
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
