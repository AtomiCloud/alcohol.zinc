using CSharp_Result;

namespace Domain.Visit;

public interface IVisitService
{
  // Records the visit on the client's local date (idempotent per user and date) and
  // returns the streak after it. Rejects dates more than MaxDaysAhead after the user's
  // today or more than MaxDaysBack before it.
  Task<Result<VisitStreak>> Record(string userId, DateOnly date, DateTime? nowUtc = null);

  Task<Result<VisitStreak>> GetStreak(string userId, DateTime? nowUtc = null);
}
