using CSharp_Result;

namespace Domain.Habit
{
    // Stake of a failed execution, so the penalty stake binding can enqueue its penalty.
    // Carries persisted int cents + basis points so the amount is computed exactly
    // as StreakRepository does (cents * bps / 10000).
    public record FailedExecutionRow(Guid ExecutionId, string UserId, Guid? CharityId, int StakeCents, string StakeCurrency, int RatioBasisPoints);

    public interface IHabitRepository
    {
        // Habit Methods (Main Entity + Version Management)
        Task<Result<List<HabitVersionPrincipal>>> GetActiveHabitVersions(string userId, DateOnly date);
        Task<Result<List<HabitVersionPrincipal>>> SearchHabits(HabitSearch habitSearch);
        Task<Result<HabitPrincipal?>> GetHabit(Guid habitId);
        Task<Result<List<HabitPrincipal>>> GetHabits(List<Guid> habitIds);  // Non-deleted only
        Task<Result<HabitVersionPrincipal?>> GetCurrentVersion(string userId, Guid habitId);
        // Creates habit + first version. routineId null => a new one-habit routine is created;
        // otherwise it must be the user's own non-deleted routine (NotFoundException failure).
        // Refuses (TierInsufficient) when the user already has the quota's number of habits.
        Task<Result<HabitVersionPrincipal>> Create(string userId, HabitVersionRecord versionRecord, Guid? routineId,
            Entitlement.Quota habits, string? pictureKey = null);
        // Creates new version + updates enabled status. pictureKey null keeps the habit's stored picture.
        Task<Result<HabitVersionPrincipal?>> Update(Guid habitId, string userId, HabitVersionRecord versionRecord, bool enabled,
            string? pictureKey = null);
        Task<Result<Unit?>> Delete(Guid habitId, string userId);                              // Soft delete habit

        // Pauses the user's listed live habits: they get no checks and don't count toward the habit
        // limit. Their streak restarts after streakResetOn. Returns how many were paused.
        Task<Result<int>> Pause(string userId, IReadOnlyList<Guid> habitIds, DateOnly streakResetOn);
        // Resumes a paused habit; refuses (TierInsufficient) when the user already has the quota's
        // number of unpaused habits. Null when the habit isn't the user's. A live habit is returned as is.
        Task<Result<HabitPrincipal?>> Resume(string userId, Guid habitId, Entitlement.Quota habits);

        // Habit order: the user's non-deleted habit ids by SortOrder, then Id.
        Task<Result<List<Guid>>> GetOrderedIds(string userId);
        // Sets each listed habit's SortOrder to its index; only the user's non-deleted habits change.
        Task<Result<Unit>> SetOrder(string userId, IReadOnlyList<Guid> orderedIds);

        // Habit Execution Methods
        // Habit task name for an execution (penalty emails); null when the execution is gone.
        Task<Result<string?>> GetTaskNameByExecutionId(Guid executionId);
        Task<Result<List<HabitExecutionPrincipal>>> SearchHabitExecutions(string userId, 
          HabitExecutionSearch habitExecutionSearch);

        // Additional helpers for overview
        Task<Result<List<HabitVersionPrincipal>>> GetVersions(string userId, Guid habitId);
        Task<Result<HabitVersionPrincipal?>> GetVersion(Guid habitVersionId);

        // Auxiliary for entitlements & protections
        Task<Result<int>> CountHabitsForUser(string userId);  // live, unpaused habits
        Task<Result<int>> CountUserSkipsForMonth(string userId, DateOnly monthStart, DateOnly monthEnd);
    }
}
