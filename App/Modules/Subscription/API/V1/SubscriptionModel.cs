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

// variant: manage | web | store | neutral (| subscribe for builds without store billing). Clients
// treat unknown variants as neutral. source: who bills the user now (web | apple | google), null when
// nothing does. allowedActions: CtaActions.
public record SubscriptionCtaRes(
  string Variant,
  string Tier,
  string? Source = null,
  List<string>? AllowedActions = null,
  DateTime? CheckedAt = null
);

public record SubscriptionCtaQuery(string? Platform, string? Storefront, bool? StoreBilling);

// Reserve a purchase before the store or web checkout opens.
public record CheckoutReq(
  string Tier,
  string Platform,
  string? Storefront
);

public record CheckoutRes(
  Guid AttemptId,
  string Route,              // store | web
  string Tier,
  string? StoreProductId,    // store: the product to buy (pro_monthly)
  string? StoreBasePlanId,   // store, Google: the base plan (monthly)
  string? HandoffUrl,        // web: signed-in checkout with the plan chosen
  DateTime? ExpiresAt,       // web: when the handoff link stops working
  long PriceCents,           // the web price; the store shows its own local price
  string Currency
);

// result: pending (the store reported a pending payment) | closed (cancelled, failed or dismissed).
public record CheckoutUpdateReq(string Result);

// A store payment zinc is waiting for, or one that waited too long.
public record PendingPurchaseRes(
  Guid AttemptId,
  string Tier,
  string Source,             // apple | google
  DateTime Until,
  bool Expired               // Ask to Buy got no answer in time: "No purchase was confirmed"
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
  int ChallengesMax = 0,  // challenges at once, separate from habits (free 2, pro 10, ultimate 50)
  string? StoreProductId = null,  // Apple and Google product (pro_monthly); null for free
  string? StoreBasePlanId = null  // Google base plan (monthly)
);

// tier: the plan in effect (free without access). status: as before (active | grace | cancelled |
// pending_activation | none) for older builds. The rest is additive.
public record SubscriptionRes(
  string UserId,
  string Tier,
  string Status,
  string? PeriodStart,
  string? PeriodEnd,
  bool CancelAtPeriodEnd,
  string? NextTier,
  string? Source = null,        // web | apple | google: who bills (or billed) the plan
  string State = "none",        // active | grace | retrying | paused | ended | none
  bool HasAccess = false,
  bool AutoRenew = false,
  string? PlanTier = null,      // the row's plan, also once it ended ("Pro ended on ...")
  string? RenewsAt = null,      // only while it renews
  string? AccessEndsAt = null,  // when access stops: period end without renewal, or grace end
  string? GraceEndsAt = null,
  string? PauseAt = null,
  string? ResumeAt = null,
  string? EndReason = null,     // expired | billing | refunded | revoked | paused
  string? EndedAt = null,
  PendingPurchaseRes? Pending = null,
  bool SupportRequired = false, // a second payment was found: contact support before paying again
  DateTime? CheckedAt = null
);
