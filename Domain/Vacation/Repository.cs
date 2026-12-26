using CSharp_Result;

namespace Domain.Vacation;

public interface IVacationRepository
{
  Task<Result<VacationPrincipal?>> Get(Guid id);
  Task<Result<VacationPrincipal?>> Get(Guid id, string? userId);
  // Refuses (TierInsufficient) when the start year already used every window of the quota.
  Task<Result<VacationPrincipal>> Create(string userId, VacationRecord record, Entitlement.Quota windows);
  Task<Result<VacationPrincipal?>> Update(Guid id, VacationRecord record);
  Task<Result<Unit?>> Delete(Guid id, string userId);
  // Deletes the user's vacations starting after the given day; returns how many.
  Task<Result<int>> DeleteStartingAfter(string userId, DateOnly day);
  Task<Result<List<VacationPrincipal>>> Search(VacationSearch search);
  Task<Result<List<VacationPrincipal>>> ListActiveForUserOnDate(string userId, DateOnly date);
  // The user's vacations that touch any day from start to end, both inclusive.
  Task<Result<List<VacationPrincipal>>> ListOverlapping(string userId, DateOnly start, DateOnly end);
  Task<Result<int>> CountWindowsForYear(string userId, int year);
  Task<Result<bool>> HasOverlap(string userId, DateOnly start, DateOnly end);
}
