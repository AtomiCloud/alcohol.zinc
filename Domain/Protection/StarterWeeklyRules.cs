using Domain.Check;

namespace Domain.Protection;

// The starter-weekly-v1 freeze rules (ClickUp z91464t5z4), as pure decisions over what the
// user's locked transaction read. Free has no freezes; a paid plan's cap is also its one-time
// starter allowance; one freeze is earned per perfect Sunday–Saturday week, up to the cap.
public static class StarterWeeklyRules
{
  // The first Sunday strictly after today: a week that already started can't earn.
  public static DateOnly NextFullSunday(DateOnly today) => today.AddDays(7 - (int)today.DayOfWeek);

  // paidTier is the effective paid tier (null when free); starter is its allowance, which is also
  // its cap. newPurchase restarts earning, as after a lapse. today is null without a valid timezone.
  public static ProtectionChange Reconcile(string userId, UserProtectionRecord p, string? paidTier, int starter,
    bool newPurchase, DateOnly? today)
  {
    if (paidTier == null)
      // A cut is permanent; the starter mark survives the lapse, earning stops.
      return new ProtectionChange(p with { FreezeCurrent = 0, EarningStartsOn = null },
        0, null);

    var cap = starter;
    var kept = Math.Min(p.FreezeCurrent, cap);
    // Only the part of this tier's allowance not claimed before, and only what fits the cap.
    var unclaimed = Math.Max(0, starter - p.StarterAllowanceClaimed);
    var balance = Math.Min(cap, kept + unclaimed);
    var earning = p.EarningStartsOn;
    if ((earning == null || newPurchase) && today is { } t) earning = NextFullSunday(t);

    var next = p with
    {
      FreezeCurrent = balance,
      StarterAllowanceClaimed = Math.Max(p.StarterAllowanceClaimed, starter),
      EarningStartsOn = earning
    };
    return new ProtectionChange(next, cap, Notice(userId, paidTier, p.FreezeCurrent, balance, cap));
  }

  // Posted with every paid reconciliation; its dedupe key keeps only the first one.
  private static FreezeNotice Notice(string userId, string tier, int before, int balance, int cap)
  {
    var plan = tier.Length == 0 ? tier : char.ToUpperInvariant(tier[0]) + tier[1..];
    var cut = before > cap ? $"Your balance was cut from {before} to {cap}, the new limit. " : string.Empty;
    var body = $"{cut}You have {balance} of {cap} freezes on your {plan} plan. A plan's starter freezes are given " +
               $"once per account. You earn 1 more freeze for each perfect Sunday to Saturday week, up to {cap}. " +
               "A freeze protects a whole missed day.";
    return new FreezeNotice($"freeze-policy-v1:{userId}", "Your freeze balance is ready", body,
      $"{{\"balance\":{balance},\"cap\":{cap}}}");
  }

  // The next week to evaluate, oldest first: never before the earning start, never one already final.
  public static DateOnly? NextWeek(UserProtectionRecord p)
  {
    if (p.EarningStartsOn is not { } start) return null;
    if (p.LastEvaluatedWeek is { } last && last.AddDays(7) > start) return last.AddDays(7);
    return start;
  }

  public static bool WeekEnded(DateOnly weekStart, DateOnly today) => today >= weekStart.AddDays(7);

  // Null defers: a check is still pending or its day hasn't settled. balance and cap are after
  // reconciliation in the same transaction.
  public static WeekDecision? Decide(WeekCounts c, DateTime nowUtc, bool paid, int balance, int cap)
  {
    if (c.Pending > 0) return null;
    if (c.LastDeadlineUtc is { } last && last + CheckWindow.Grace > nowUtc) return null;
    if (!paid) return new WeekDecision(FreezeWeekOutcome.Ineligible, 0);
    // At least one Done; everything else excused by a vacation. Rest days have no check.
    var perfect = c.Done > 0 && !Fails(c.Missed, c.Skipped, c.Frozen);
    if (!perfect) return new WeekDecision(FreezeWeekOutcome.NotPerfect, 0);
    return balance < cap
      ? new WeekDecision(FreezeWeekOutcome.Earned, 1)
      : new WeekDecision(FreezeWeekOutcome.AtCap, 0);
  }

  // A Skip, Freeze or Miss anywhere in the week stops it from earning.
  private static bool Fails(int missed, int skipped, int frozen) => missed + skipped + frozen > 0;

  // One day of the current week, for the app. A bad check settles the day even while others are
  // open; a scheduled day without checks yet is still to come.
  public static PerfectDayState Day(IReadOnlyCollection<DayStatusCount> checks, bool scheduledLater)
  {
    int N(CheckStatus s) => checks.Where(c => c.Status == s).Sum(c => c.Count);
    if (Fails(N(CheckStatus.Missed), N(CheckStatus.Skipped), N(CheckStatus.Frozen))) return PerfectDayState.NotPerfect;
    if (N(CheckStatus.Pending) > 0) return PerfectDayState.Pending;
    if (checks.Count == 0) return scheduledLater ? PerfectDayState.Pending : PerfectDayState.Rest;
    return PerfectDayState.Perfect;
  }

  // The week as Decide will see it once it ends: any bad day fails it, open days keep it pending,
  // and it needs at least one Done (vacation-only or empty weeks earn nothing).
  public static PerfectDayState Week(IReadOnlyCollection<PerfectWeekDay> days, int done)
  {
    if (days.Any(d => d.State == PerfectDayState.NotPerfect)) return PerfectDayState.NotPerfect;
    if (days.Any(d => d.State == PerfectDayState.Pending)) return PerfectDayState.Pending;
    return done > 0 ? PerfectDayState.Perfect : PerfectDayState.NotPerfect;
  }

  public static DateOnly WeekStart(DateOnly date) => date.AddDays(-(int)date.DayOfWeek);
}
