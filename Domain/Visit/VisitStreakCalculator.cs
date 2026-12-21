namespace Domain.Visit;

public static class VisitStreakCalculator
{
  // dates: the user's visit dates in any order (upload order may differ from date order
  // after an offline sync). today: the user's local date in their Today time zone.
  public static VisitStreak Compute(IEnumerable<DateOnly> dates, DateOnly today)
  {
    var sorted = dates.Distinct().Order().ToList();

    // Best: the longest run of consecutive dates. A missed day restarts the run at 1.
    int run = 0, best = 0;
    for (var i = 0; i < sorted.Count; i++)
    {
      run = i > 0 && sorted[i - 1].AddDays(1) == sorted[i] ? run + 1 : 1;
      best = Math.Max(best, run);
    }

    // Current: the run ending at the last visit, while that visit is today or yesterday.
    // A visit dated after today (a phone ahead of the saved time zone) also counts.
    DateOnly? last = sorted.Count > 0 ? sorted[^1] : null;
    DateOnly? previous = sorted.Count > 1 ? sorted[^2] : null;
    var current = last != null && last.Value >= today.AddDays(-1) ? run : 0;
    var runStart = last?.AddDays(1 - current);

    var week = Enumerable.Range(0, 7)
      .Select(i => today.AddDays(i - 6))
      .Select(d => new VisitDay(d, current > 0 && d >= runStart && d <= last))
      .ToList();

    return new VisitStreak
    {
      Current = current,
      Best = best,
      Today = today,
      LastVisit = last,
      PreviousVisit = previous,
      Last7Days = week
    };
  }
}
