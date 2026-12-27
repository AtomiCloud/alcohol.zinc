namespace Domain.Challenge;

// One member's result on one quest date. Final: their check can no longer change. Practice: their
// first date. Resting: away for 3 dates in a row. Members count only on dates before they left.
public record MemberOutcome(string UserId, MemberDayStatus Status, bool Final, bool Practice = false,
  bool Resting = false);

public record DayVerdict(DateOnly Date, DayResult Result, int StreakAfter, int BestAfter, int GraceUsed);

// The group streak rules. Pure, so the rules are tested apart from storage.
public static class TeamStreak
{
  // Grace days renew each Monday.
  public static DateOnly WeekOf(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

  // The group's grace days for a week: 1 for each friend taking part in it.
  public static int GracePool(IEnumerable<(DateOnly StartsOn, DateOnly? LeftOn)> members, DateOnly week) =>
    members.Count(m => m.StartsOn <= week.AddDays(6) && (m.LeftOn == null || m.LeftOn >= week));

  // Confirms dates in order from the first unconfirmed one, and stops at the first date whose
  // results aren't all final: a later date never confirms before an earlier one. graceLeft: the
  // group's grace days left in each week (by its Monday); spent as dates confirm.
  public static List<DayVerdict> ConfirmInOrder(ChallengeStreak streak,
    IEnumerable<(DateOnly Date, List<MemberOutcome> Members)> dates, IDictionary<DateOnly, int> graceLeft)
  {
    var verdicts = new List<DayVerdict>();
    var (current, best) = (streak.Current, streak.Best);
    foreach (var (date, members) in dates.OrderBy(d => d.Date))
    {
      if (streak.ConfirmedThrough is { } through && date <= through) continue;
      var week = WeekOf(date);
      var verdict = Confirm(date, current, best, members, graceLeft.TryGetValue(week, out var left) ? left : 0);
      if (verdict == null) break;
      if (verdict.GraceUsed > 0) graceLeft[week] = left - verdict.GraceUsed;
      (current, best) = (verdict.StreakAfter, verdict.BestAfter);
      verdicts.Add(verdict);
    }

    return verdicts;
  }

  // Null while any member's result can still change.
  // - A first date or a rest counts only when done. Nobody counting: no change.
  // - Everyone counting finished: +1.
  // - Otherwise each miss (skips, freezes and vacations alike) takes 1 grace day. With enough left
  //   the streak still grows; without, it resets to 0 and no grace day is spent.
  public static DayVerdict? Confirm(DateOnly date, int current, int best, IReadOnlyList<MemberOutcome> members,
    int graceLeft)
  {
    if (members.Any(m => !m.Final || m.Status is MemberDayStatus.Open or MemberDayStatus.Waiting)) return null;
    var counted = members.Where(m => m.Status != MemberDayStatus.NotScheduled &&
                                     (m.Status == MemberDayStatus.Done || (!m.Practice && !m.Resting))).ToList();
    if (counted.Count == 0) return new DayVerdict(date, DayResult.Held, current, best, 0);

    var grown = (current + 1, Math.Max(best, current + 1));
    var unfinished = counted.Where(m => m.Status != MemberDayStatus.Done).ToList();
    if (unfinished.Count == 0) return new DayVerdict(date, DayResult.EveryoneFinished, grown.Item1, grown.Item2, 0);

    if (unfinished.Count <= graceLeft)
      return new DayVerdict(date, DayResult.Covered, grown.Item1, grown.Item2, unfinished.Count);
    return new DayVerdict(date, DayResult.Reset, 0, best, 0);
  }

  // Resting: the member's last RestAfterMisses scheduled dates (newest first) were all missed.
  public static bool Resting(IEnumerable<MemberDayStatus> earlierNewestFirst)
  {
    var last = earlierNewestFirst.Take(ChallengeRules.RestAfterMisses).ToList();
    return last.Count == ChallengeRules.RestAfterMisses && last.All(s => s == MemberDayStatus.Missed);
  }
}
