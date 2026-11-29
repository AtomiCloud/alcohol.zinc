using CSharp_Result;

namespace Domain.Protection;

public interface IFreezeCapService
{
  // Cuts the user's banked freezes to their current cap and, under starter-weekly-v1, grants
  // the plan's unclaimed starter allowance. Returns the committed balance, cap and policy.
  // Cut freezes are gone; a later higher cap does not restore them.
  Task<Result<FreezeBalance>> Reconcile(string userId);

  // Reconcile after a successful new purchase: also restarts weekly earning at the next full week.
  Task<Result<FreezeBalance>> OnPaidPurchase(string userId);

  // Protects a missed date with one freeze (idempotent per user and date).
  Task<Result<bool>> Spend(string userId, DateOnly date);

  // Evaluates up to maxWeeks ended weeks, oldest first. Nothing before the policy is active.
  Task<Result<FreezeRunResult>> EvaluateWeeks(string userId, int maxWeeks);

  Task<Result<bool>> PolicyActive();
}
