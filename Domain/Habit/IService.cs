using CSharp_Result;

namespace Domain.Habit;

public interface IHabitService
{
  Task<Result<List<HabitVersionPrincipal>>> SearchHabits(HabitSearch habitSearch);
  Task<Result<HabitVersionPrincipal?>> GetCurrentHabitVersion(string userId, Guid habitId);
  // The user's live habits among habitIds (habit-level fields such as the picture key).
  Task<Result<List<HabitPrincipal>>> GetHabits(string userId, List<Guid> habitIds);
  Task<Result<HabitVersionPrincipal>> Create(string userId, HabitVersionRecord versionRecord, Guid? routineId,
    string? pictureKey = null);
  // pictureKey null keeps the habit's stored picture.
  Task<Result<HabitVersionPrincipal?>> Update(string userId, Guid habitId, HabitVersionRecord versionRecord, bool enabled,
    string? pictureKey = null);
  Task<Result<Unit?>> Delete(Guid habitId, string userId);
  // Moves the listed habits to the top in the given order; returns the user's final order.
  Task<Result<List<Guid>>> Reorder(string userId, List<Guid> habitIds);
  // Idempotent: a day already Done (by any proof) returns its execution and who settled it.
  // NotFound when the habit isn't the user's, enabled and unpaused. CheckDayNotOpenException
  // when no day is open (unscheduled, or settled another way: skipped, frozen, missed, vacation).
  Task<Result<CompletedHabit>> CompleteHabit(string userId, Guid habitVersionId, string? notes);
  // month: the user's local month, which the monthly skip limit counts in.
  Task<Result<HabitExecutionPrincipal>> SkipHabit(string userId, Guid habitVersionId, string? notes,
    Allowance.UserMonthWindow month);
  // Undoes a completion tapped in the app on localDate (default: the user's today); see ICheckService.Undo.
  Task<Result<Check.CheckPrincipal>> UndoCompletion(string userId, Guid habitVersionId, DateOnly? localDate,
    DateTime? nowUtc = null);
  Task<Result<List<HabitExecutionPrincipal>>> SearchHabitExecutions(string userId, HabitExecutionSearch habitExecutionSearch);
}
