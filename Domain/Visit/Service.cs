using CSharp_Result;
using Domain.Allowance;
using Domain.Exceptions;

namespace Domain.Visit;

public class VisitService(IVisitRepository repo, IAllowanceService allowance) : IVisitService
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
          .ThenAwait(_ => repo.ListDates(userId))
          .Then(dates => VisitStreakCalculator.Compute(dates, t.Today), Errors.MapNone);
      });
  }

  public Task<Result<VisitStreak>> GetStreak(string userId, DateTime? nowUtc = null)
  {
    return allowance.GetUserToday(userId, nowUtc)
      .ThenAwait(t => repo.ListDates(userId)
        .Then(dates => VisitStreakCalculator.Compute(dates, t.Today), Errors.MapNone));
  }
}
