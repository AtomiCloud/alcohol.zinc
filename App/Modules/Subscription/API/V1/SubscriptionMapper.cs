using System.Globalization;
using App.StartUp.Options;
using Domain.Subscription;

namespace App.Modules.Subscription.API.V1;

public static class SubscriptionMapper
{
  // Public plan catalog, cheapest first. The int.MaxValue sentinel is exposed
  // as an unlimited flag so no client ever renders 2147483647.
  // freezePolicy is the active freeze policy: under starter-weekly-v1 freezeBase reports its hard cap.
  public static List<PlanRes> ToPlansRes(this SubscriptionOption opt, string? freezePolicy = null)
  {
    return opt.Tiers
      .OrderBy(t => t.Value.PriceCents)
      .Select(t => new PlanRes(
        t.Key,
        t.Value.PriceCents,
        t.Value.Currency,
        t.Value.HabitsMax == int.MaxValue ? null : t.Value.HabitsMax,
        t.Value.HabitsMax == int.MaxValue,
        t.Value.SkipsMonthly,
        t.Value.VacationWindowsYearly,
        freezePolicy == null ? t.Value.FreezeBase : t.Value.FreezeStarter,
        t.Value.VacationMaxDays,
        freezePolicy,
        t.Value.Features,
        t.Value.ChallengesMax,
        t.Value.StoreProductId,
        t.Value.StoreBasePlanId))
      .ToList();
  }

  public static DowngradePreviewRes ToRes(this Domain.Habit.DowngradePreview p) =>
    new(p.Tier, p.HabitsMax == int.MaxValue ? null : p.HabitsMax,
      p.Habits.Select(h => new DowngradeHabitRes(h.HabitId, h.Task, h.Keep, h.CurrentStreak, h.SuspendedProof))
        .ToList());

  public static SubscriptionEventRes ToRes(this SubscriptionEventPrincipal e) =>
    new(e.Id, e.Record.Type, e.Record.FromTier, e.Record.ToTier,
      e.Record.Amount?.Amount.ToString("F2", CultureInfo.InvariantCulture),
      e.Record.Amount?.Currency.Code, e.Record.IntentId, e.Record.ChargeKey,
      DateTime.SpecifyKind(e.Record.OccurredAtUtc, DateTimeKind.Utc));

  public static SubscriptionEventSearch ToDomain(this SubscriptionEventQuery q, string userId) =>
    new() { UserId = userId, Limit = q.Limit ?? 20, Skip = q.Skip ?? 0 };

  // No subscription row (or one that grants nothing) presents as the free tier.
  public static SubscriptionRes ToFreeRes(string userId)
  {
    return new SubscriptionRes(
      userId,
      SubscriptionService.FreeTier,
      "none",
      null,
      null,
      false,
      null
    );
  }

  private static readonly TimeSpan ExpiredPendingShown = TimeSpan.FromDays(7);

  private static string? Iso(DateTime? d) => d?.ToString("O");

  // The full view for the app: the plan in effect plus what happened to the row (retrying, paused,
  // ended and why), a store payment zinc waits for, and the support flag.
  public static SubscriptionRes ToRes(string userId, UserSubscriptionPrincipal? row, ISubscriptionPlanProvider plans,
    SubscriptionCheckoutPrincipal? open, bool supportRequired, DateTime now)
  {
    var effective = EffectiveSubscription.Resolve(row, plans, now);
    var res = (effective?.ToRes() ?? ToFreeRes(userId)) with { SupportRequired = supportRequired, CheckedAt = now };

    if (open is { Record.Status: CheckoutStatus.Pending } && now < open.Record.Until + ExpiredPendingShown)
      res = res with
      {
        Pending = new PendingPurchaseRes(open.Id, open.Record.Tier, open.Record.Source.ToString().ToLowerInvariant(),
          open.Record.Until, open.Record.Until <= now)
      };

    if (row == null || row.Record.Status == SubscriptionStatus.PendingActivation) return res;

    var rec = row.Record;
    var store = rec.Source != SubscriptionSource.Web;
    var holder = EffectiveSubscription.Holder(row, plans, now);
    var state = effective != null ? (rec.Status == SubscriptionStatus.Grace ? "grace" : "active")
      : holder != null && rec.ResumeAt > now ? "paused"
      : holder != null ? "retrying"
      : "ended";

    DateTime? graceEnds = null;
    if (state == "grace")
      graceEnds = store
        ? rec.GraceEndsAt
        : rec.PeriodEnd.AddDays(plans.GetPlan(rec.NextTier ?? rec.Tier) is var p && p.IsSuccess()
          ? p.Get().GracePeriodDays
          : 0);

    var autoRenew = effective != null && !rec.CancelAtPeriodEnd;
    var accessEnds = state == "grace" ? graceEnds
      : state == "active" && rec.PauseAt != null ? rec.PauseAt
      : state == "active" && !autoRenew ? rec.PeriodEnd
      : null;
    var endReason = state != "ended" ? null
      : store ? rec.EndReason
      : rec.CancelAtPeriodEnd ? SubscriptionEndReasons.Expired : SubscriptionEndReasons.Billing;

    return res with
    {
      Source = rec.Source.ToString().ToLowerInvariant(),
      State = state,
      HasAccess = effective != null,
      AutoRenew = autoRenew,
      PlanTier = rec.Tier,
      RenewsAt = state == "active" && autoRenew ? Iso(rec.PeriodEnd) : null,
      AccessEndsAt = Iso(accessEnds),
      GraceEndsAt = Iso(graceEnds),
      PauseAt = Iso(rec.PauseAt),
      ResumeAt = Iso(rec.ResumeAt),
      EndReason = endReason,
      EndedAt = state == "ended" ? Iso(rec.PeriodEnd) : null
    };
  }

  public static SubscriptionRes ToRes(this UserSubscriptionPrincipal p)
  {
    var rec = p.Record;
    return new SubscriptionRes(
      rec.UserId,
      rec.Tier,
      rec.Status.ToString().ToLowerInvariant(),
      rec.PeriodStart.ToString("O"),
      rec.PeriodEnd.ToString("O"),
      rec.CancelAtPeriodEnd,
      rec.NextTier
    );
  }
}
