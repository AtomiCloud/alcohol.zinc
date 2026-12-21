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
        t.Value.ChallengesMax))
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
