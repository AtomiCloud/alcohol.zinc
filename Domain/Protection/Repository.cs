using CSharp_Result;

namespace Domain.Protection;

// Every write runs in one transaction under the user's lock (the same lock as the quotas and
// subscription changes): it reads a ProtectionSnapshot, asks the domain to decide, and commits.
public interface IProtectionRepository
{
  Task<Result<UserProtectionPrincipal?>> GetProtection(string userId);

  // Whether a freeze policy was activated (a durable marker, read fresh every time).
  Task<Result<bool>> IsPolicyActive(string policy);

  // Commits the decided state (and its one-time notice) and returns the committed balance and cap.
  Task<Result<FreezeBalance>> Reconcile(string userId, Func<ProtectionSnapshot, ProtectionChange> reconcile);

  // Reconciles, then protects the date: an already-protected date returns true without a second
  // debit; otherwise one freeze is spent if the reconciled balance has one.
  Task<Result<bool>> TryConsumeFreeze(string userId, DateOnly date,
    Func<ProtectionSnapshot, ProtectionChange> reconcile);

  // Reconciles, then evaluates the one week planWeek picks (null: none due). decide gets that
  // week's recorded checks; null defers without writing a row. A decision writes the final week
  // row, its credit and the cursor together.
  Task<Result<WeekStepResult>> EvaluateWeek(string userId,
    Func<ProtectionSnapshot, ProtectionChange> reconcile,
    Func<ProtectionSnapshot, ProtectionChange, DateOnly?> planWeek,
    Func<ProtectionSnapshot, ProtectionChange, WeekCounts, WeekDecision?> decide);

  // The user's recorded checks per local date and status in [from, to], deleted habits included
  // (the same checks the weekly evaluation counts). Read-only.
  Task<Result<List<DayStatusCount>>> CountDays(string userId, DateOnly from, DateOnly to);

  // A page of user ids, in id order, after the given one.
  Task<Result<List<string>>> ListUserIds(string? afterUserId, int limit);
}
