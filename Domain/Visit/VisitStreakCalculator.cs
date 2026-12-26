namespace Domain.Visit;

public static class VisitStreakCalculator
{
  // dates: the user's visit dates in any order (upload order may differ from date order
  // after an offline sync). today: the user's local date in their Today time zone.
  // vacations: the user's vacation ranges, start and end inclusive. A vacation day keeps the
  // run alive without adding to it, so a trip never breaks the visit streak.
  public static VisitStreak Compute(IEnumerable<DateOnly> dates, DateOnly today,
    IEnumerable<(DateOnly Start, DateOnly End)>? vacations = null)
  {
    var sorted = dates.Distinct().Order().ToList();
    var ranges = vacations?.ToList() ?? [];
    bool OnVacation(DateOnly d) => ranges.Any(r => r.Start <= d && d <= r.End);

    // True when every day strictly between from and to is a vacation day.
    bool Bridged(DateOnly from, DateOnly to)
    {
      for (var d = from.AddDays(1); d < to; d = d.AddDays(1))
        if (!OnVacation(d)) return false;
      return true;
    }

    // Best: the longest run of visits joined by vacation days. A missed day restarts the run at 1.
    int run = 0, best = 0;
    DateOnly? runStart = null;
    for (var i = 0; i < sorted.Count; i++)
    {
      var joined = i > 0 && Bridged(sorted[i - 1], sorted[i]);
      run = joined ? run + 1 : 1;
      if (!joined) runStart = sorted[i];
      best = Math.Max(best, run);
    }

    // Current: the run ending at the last visit, while every day from then to yesterday is a
    // vacation day. A visit dated after today (a phone ahead of the saved time zone) also counts.
    DateOnly? last = sorted.Count > 0 ? sorted[^1] : null;
    DateOnly? previous = sorted.Count > 1 ? sorted[^2] : null;
    var current = last != null && (last.Value >= today || Bridged(last.Value, today)) ? run : 0;
    var visits = sorted.ToHashSet();

    var week = Enumerable.Range(0, 7)
      .Select(i => today.AddDays(i - 6))
      .Select(d => new VisitDay(d, current > 0 && d >= runStart && d <= last && visits.Contains(d), OnVacation(d)))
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
