using CSharp_Result;
using Domain.Allowance;
using Domain.Exceptions;
using Domain.Vacation;

namespace Domain.Visit;

public class VisitService(IVisitRepository repo, IVacationRepository vacations, IAllowanceService allowance)
  : IVisitService
{
  // Offline opens sync later on their real local date; a month covers a long trip offline.
  public const int MaxDaysBack = 30;
  // The phone may reach a new date before its time zone change syncs to the server.
  public const int MaxDaysAhead = 1;

  public Task<Result<VisitStreak>> Record(string userId, DateOnly date, DateTime? nowUtc = null)
  {
    return allowance.GetUserToday(userId, nowUtc)
      .ThenAwait(async t =>
      {
        if (date > t.Today.AddDays(MaxDaysAhead))
          return (Result<VisitStreak>)new InvalidRequestException("date", "Date is in the future");
        if (date < t.Today.AddDays(-MaxDaysBack))
          return new InvalidRequestException("date", $"Date is more than {MaxDaysBack} days ago");

        return await repo.Create(userId, new VisitRecord { Date = date })
          .ThenAwait(_ => Compute(userId, t.Today));
      });
  }

  public Task<Result<VisitStreak>> GetStreak(string userId, DateTime? nowUtc = null)
  {
    return allowance.GetUserToday(userId, nowUtc)
      .ThenAwait(t => Compute(userId, t.Today));
  }

  // Vacations from the first visit (or the shown week) to today: enough for every run and Last7Days.
  private Task<Result<VisitStreak>> Compute(string userId, DateOnly today)
  {
    return repo.ListDates(userId)
      .ThenAwait(dates =>
      {
        var start = dates.Append(today.AddDays(-6)).Min();
        return vacations.ListOverlapping(userId, start, today)
          .Then(v => VisitStreakCalculator.Compute(dates, today,
            v.Select(x => (x.Record.StartDate, x.Record.EndDate))), Errors.MapNone);
      });
  }
}
