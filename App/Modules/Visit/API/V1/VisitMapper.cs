using App.Utility;
using Domain.Visit;

namespace App.Modules.Visit.API.V1;

public static class VisitMapper
{
  public static VisitStreakRes ToRes(this VisitStreak s) =>
    new(
      s.Current,
      s.Best,
      s.Today.ToStandardDateFormat(),
      s.LastVisit?.ToStandardDateFormat(),
      s.PreviousVisit?.ToStandardDateFormat(),
      s.Last7Days.Select(d => new VisitDayRes(d.Date.ToStandardDateFormat(), d.Ticked, d.Vacation)).ToList()
    );
}
