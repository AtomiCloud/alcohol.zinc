using CSharp_Result;
using Domain.Charity;

namespace Domain.Habit;

public record HabitVersionMeta(Guid Id, ushort Version, bool IsActive);

public record HabitOverviewItem
(
  Guid HabitId,
  string Name,
  string? NotificationTime,   // "HH:mm" or null
  string Timezone,
  string[] DaysOfWeek,
  decimal StakeAmount,
  string StakeCurrency,
  bool Enabled,
  CharityPrincipal? Charity,  // null for a habit without a money stake
  HabitStreakStatus Status,
  int TimeLeftToEodMinutes,
  HabitVersionMeta Version,
  decimal TotalDebtAmount,
  // End of today's check (absolute): the user's next local midnight, null when the habit isn't scheduled today.
  DateTime? TodayDeadlineUtc,
  // How the habit is proven: "nfc" when a tag is linked, otherwise "manual".
  string Proof,
  Guid? RoutineId,
  int SortOrder,    // position in the user's habit list; items come in this order
  string? HabitTime, // "HH:mm" or null: when the user plans to do it
  // Today's Done came from a tap in the app and the day hasn't settled, so the user can undo it.
  bool CanUndo,
  // The stored proof the user's plan doesn't run ("strava" on Free); Proof is then what runs
  // instead. Null when nothing is suspended. An upgrade brings it back.
  string? SuspendedProof,
  // Paused (by a plan drop or the user): no checks, not counted toward the habit limit.
  bool Paused,
  // The habit's first day: the local date (user's timezone) it was created on. It has no
  // place on earlier days.
  DateOnly FirstDay,
  // The habit's picture key (habit-level); null when none was chosen.
  string? PictureKey,
  // A challenge habit: its challenge and dates (Timezone is then its locked timezone). Null otherwise.
  Guid? ChallengeId = null,
  DateOnly? StartsOn = null,
  DateOnly? EndsOn = null
);

public record HabitOverviewSearch(string UserId, int Limit, int Skip);

public record HabitOverviewSummary(
  List<HabitOverviewItem> Items,
  decimal TotalUserDebtAmount,
  int UsedSkip,
  int TotalSkip
);

public interface IHabitOverviewService
{
  Task<Result<HabitOverviewSummary>> GetOverview(HabitOverviewSearch search, string skipsMonthlyKey, DateTime? nowUtc = null);
}
