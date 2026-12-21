namespace Domain.Challenge;

// One member's result on one challenge date. Final: their check can no longer change (the day has
// settled, including any wait for late proof). Departed: they left with this check still theirs.
public record MemberOutcome(string UserId, MemberDayStatus Status, bool Final, bool Departed = false);

public record DayVerdict(DateOnly Date, DayResult Result, int StreakAfter, int BestAfter, List<string> GraceUsedBy);

// The team streak rules (A1). Pure, so the rules are tested apart from storage.
public static class TeamStreak
{
  // Confirms dates in order from the first unconfirmed one, and stops at the first date whose
  // results aren't all final: a later date never confirms before an earlier one. graceLeft: who
  // still has their 1 grace day; it is spent as dates confirm.
  public static List<DayVerdict> ConfirmInOrder(ChallengeStreak streak,
    IEnumerable<(DateOnly Date, List<MemberOutcome> Members)> dates, ISet<string> graceLeft)
  {
    var verdicts = new List<DayVerdict>();
    var (current, best) = (streak.Current, streak.Best);
    foreach (var (date, members) in dates.OrderBy(d => d.Date))
    {
      if (streak.ConfirmedThrough is { } through && date <= through) continue;
      var verdict = Confirm(date, current, best, members, graceLeft);
      if (verdict == null) break;
      foreach (var u in verdict.GraceUsedBy) graceLeft.Remove(u);
      (current, best) = (verdict.StreakAfter, verdict.BestAfter);
      verdicts.Add(verdict);
    }

    return verdicts;
  }

  // Null while any member's result can still change.
  // - Everyone finished: +1.
  // - Otherwise everyone still in who didn't finish (skips, freezes and vacations count alike) must
  //   have a grace day left: each uses 1 and the streak holds. Anyone without one resets it to 0.
  // - Someone who left can't earn the team a day: if only they didn't finish, the streak holds and
  //   no grace day is used.
  public static DayVerdict? Confirm(DateOnly date, int current, int best, IReadOnlyList<MemberOutcome> members,
    ISet<string> graceLeft)
  {
    if (members.Any(m => !m.Final || m.Status is MemberDayStatus.Open or MemberDayStatus.Waiting)) return null;
    var counted = members.Where(m => m.Status != MemberDayStatus.NotScheduled).ToList();
    var unfinished = counted.Where(m => m.Status != MemberDayStatus.Done).ToList();
    if (unfinished.Count == 0)
      return new DayVerdict(date, DayResult.EveryoneFinished, current + 1, Math.Max(best, current + 1), []);

    var staying = unfinished.Where(m => !m.Departed).Select(m => m.UserId).ToList();
    if (staying.Count == 0) return new DayVerdict(date, DayResult.Held, current, best, []);
    if (staying.All(graceLeft.Contains)) return new DayVerdict(date, DayResult.Held, current, best, staying);
    return new DayVerdict(date, DayResult.Reset, 0, best, []);
  }
}
