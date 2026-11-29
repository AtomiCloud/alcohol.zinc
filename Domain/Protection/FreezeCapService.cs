using CSharp_Result;
using Domain.Entitlement;
using Domain.Habit;
using Domain.Subscription;

namespace Domain.Protection;

// Decides freeze balances. Until starter-weekly-v1 is activated, the legacy rule stays: the cap
// is the plan's base plus a streak bonus, nothing is granted or earned. After it, the
// StarterWeeklyRules apply. The policy is read inside each locked transaction, never cached.
public class FreezeCapService(
  IProtectionRepository protectionRepo,
  IStreakRepository streakRepo,
  IEntitlementService entitlement,
  ISubscriptionPlanProvider plans
) : IFreezeCapService
{
  public Task<Result<bool>> PolicyActive() => protectionRepo.IsPolicyActive(FreezePolicies.StarterWeeklyV1);

  public Task<Result<FreezeBalance>> Reconcile(string userId) => this.Reconcile(userId, false);

  public Task<Result<FreezeBalance>> OnPaidPurchase(string userId) => this.Reconcile(userId, true);

  private async Task<Result<FreezeBalance>> Reconcile(string userId, bool newPurchase)
  {
    var legacy = await this.LegacyCap(userId, needed: true);
    if (legacy.IsFailure()) return legacy.FailureOrDefault();
    return await protectionRepo.Reconcile(userId, s => this.Decide(s, legacy.Get(), newPurchase));
  }

  public async Task<Result<bool>> Spend(string userId, DateOnly date)
  {
    // The legacy cap only matters with a balance; it loads all executions for the streak bonus.
    var protection = await protectionRepo.GetProtection(userId);
    if (protection.IsFailure()) return protection.FailureOrDefault();
    var legacy = await this.LegacyCap(userId, needed: protection.Get()?.Record.FreezeCurrent > 0);
    if (legacy.IsFailure()) return legacy.FailureOrDefault();
    return await protectionRepo.TryConsumeFreeze(userId, date, s => this.Decide(s, legacy.Get(), false));
  }

  public async Task<Result<FreezeRunResult>> EvaluateWeeks(string userId, int maxWeeks)
  {
    var active = await this.PolicyActive();
    if (active.IsFailure()) return active.FailureOrDefault();
    if (!active.Get()) return new FreezeRunResult(0, 0, false, false);

    int credited = 0, recorded = 0;
    for (var i = 0; i < maxWeeks; i++)
    {
      var step = await protectionRepo.EvaluateWeek(userId, s => this.Decide(s, null, false), PlanWeek, this.DecideWeek);
      if (step.IsFailure()) return step.FailureOrDefault();
      var r = step.Get();
      if (r.Step != WeekStep.Recorded) return new FreezeRunResult(credited, recorded, r.Step == WeekStep.Deferred, false);
      recorded++;
      credited += r.Amount;
    }

    // The batch is full; any later weeks wait for the next tick.
    return new FreezeRunResult(credited, recorded, false, true);
  }

  // The legacy cap, computed only while the policy is inactive and a cap is needed. A policy can't
  // be deactivated, so a cap read before the transaction is still the one to use inside it.
  private async Task<Result<int?>> LegacyCap(string userId, bool needed)
  {
    if (!needed) return (int?)null;
    var active = await this.PolicyActive();
    if (active.IsFailure()) return active.FailureOrDefault();
    if (active.Get()) return (int?)null;
    return await streakRepo.GetUserMaxStreakAcrossHabits(userId)
      .ThenAwait(maxStreak => entitlement.GetFreezeCapForUser(userId, maxStreak))
      .Then(cap => (int?)cap, Errors.MapNone);
  }

  private ProtectionChange Decide(ProtectionSnapshot s, int? legacyCap, bool newPurchase)
  {
    if (!s.PolicyActive)
    {
      // Legacy: cut to the cap; no cap computed means no balance to cut.
      var cap = legacyCap ?? s.Protection.FreezeCurrent;
      return new ProtectionChange(s.Protection with { FreezeCurrent = Math.Min(s.Protection.FreezeCurrent, cap) },
        cap, null);
    }

    var tier = this.PaidTier(s);
    return StarterWeeklyRules.Reconcile(s.UserId, s.Protection, tier, tier == null ? 0 : this.Starter(tier),
      newPurchase, Today(s));
  }

  private static DateOnly? PlanWeek(ProtectionSnapshot s, ProtectionChange c)
  {
    if (!s.PolicyActive || Today(s) is not { } today) return null; // no valid timezone: defer
    var week = StarterWeeklyRules.NextWeek(c.Protection);
    return week is { } w && StarterWeeklyRules.WeekEnded(w, today) ? w : null;
  }

  private WeekDecision? DecideWeek(ProtectionSnapshot s, ProtectionChange c, WeekCounts counts) =>
    StarterWeeklyRules.Decide(counts, s.NowUtc, this.PaidTier(s) != null, c.Protection.FreezeCurrent, c.Cap);

  private string? PaidTier(ProtectionSnapshot s) =>
    EffectiveSubscription.Resolve(s.Subscription, plans, s.NowUtc)?.Record.Tier;

  private int Starter(string tier)
  {
    var plan = plans.GetPlan(tier);
    return plan.IsSuccess() && plan.Get().Caps.TryGetValue(FreezePolicies.StarterFreezesKey, out var n) ? n : 0;
  }

  private static DateOnly? Today(ProtectionSnapshot s) =>
    !string.IsNullOrWhiteSpace(s.Timezone) && TimeZoneInfo.TryFindSystemTimeZoneById(s.Timezone, out var tz)
      ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(s.NowUtc, DateTimeKind.Utc), tz))
      : null;
}
