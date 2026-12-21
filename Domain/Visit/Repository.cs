using CSharp_Result;

namespace Domain.Visit;

public interface IVisitRepository
{
  // Idempotent: returns the existing row when the user already visited on that date.
  Task<Result<VisitPrincipal>> Create(string userId, VisitRecord record);

  // Every visit date of the user. At most 1 row per day, so this stays small.
  Task<Result<List<DateOnly>>> ListDates(string userId);
}
