using Domain.Check;

namespace Domain.Challenge;

// When a challenge may start and when joining closes. Each person's day starts at midnight in their
// own timezone, so the start that counts is the earliest of those midnights.
public static class ChallengeTiming
{
  public static DateTime FirstMidnightUtc(DateOnly date, IEnumerable<string> timezones) =>
    timezones.Select(tz => CheckWindow.For(date, CheckWindow.Resolve(tz)).OpensAtUtc).Min();

  // Everyone gets at least 48 hours between the invite and their first midnight.
  public static bool StartsInTime(DateOnly start, IReadOnlyCollection<string> timezones, DateTime nowUtc) =>
    FirstMidnightUtc(start, timezones) >= nowUtc + ChallengeRules.MinLeadTime;

  // The first date on one of the days that gives everyone 48 hours.
  public static DateOnly EarliestStart(string[] daysOfWeek, IReadOnlyCollection<string> timezones, DateTime nowUtc)
  {
    var d = DateOnly.FromDateTime(nowUtc);
    for (var i = 0; i < 30; i++, d = d.AddDays(1))
      if (daysOfWeek.Any(x => string.Equals(x, d.DayOfWeek.ToString(), StringComparison.OrdinalIgnoreCase))
          && StartsInTime(d, timezones, nowUtc))
        return d;
    return d;
  }

  // The earlier of 7 days after sending and the first midnight among the team.
  public static DateTime JoinDeadline(DateOnly start, IEnumerable<string> timezones, DateTime nowUtc)
  {
    var first = FirstMidnightUtc(start, timezones);
    var week = nowUtc + ChallengeRules.JoinWindow;
    return first < week ? first : week;
  }
}
