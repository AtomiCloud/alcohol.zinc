public record CreateHabitReq(
    string Task,
    string[] DaysOfWeek,
    string? NotificationTime, // "HH:mm" or null: the phone reminder, none when null
    string Stake,            // string decimal (e.g. "10.50")
    Guid? CharityId,         // Needed only when Stake > 0; null or empty: no charity
    string Timezone,         // string (e.g. "Asia/Singapore", "America/New_York")
    string? DeadlineTime = null, // Ignored: every habit's day ends at local midnight (old app builds still send it)
    Guid? RoutineId = null,  // Optional: existing routine of the user; omitted => new one-habit routine
    string? HabitTime = null, // "HH:mm" or null: when the user plans to do it
    string? PictureKey = null // Optional picture key ([a-z0-9_-], up to 32); null or blank: none
);

public record UpdateHabitReq(
    string Task,
    string[] DaysOfWeek,
    string? NotificationTime, // "HH:mm" or null: the phone reminder, none when null
    string? Stake,           // Missing or null: keep the stored stake and charity (CharityId is ignored)
    Guid? CharityId,         // Needed only when Stake > 0; null or empty: no charity
    bool Enabled,
    string Timezone,         // string (e.g. "Asia/Singapore", "America/New_York")
    string? DeadlineTime = null, // Ignored: every habit's day ends at local midnight (old app builds still send it)
    string? HabitTime = null, // "HH:mm" or null: when the user plans to do it
    string? PictureKey = null // Missing, null or blank: keep the stored picture; otherwise replace it
);

public record HabitRes(
    Guid Id,                 // Habit ID (main entity)
    ushort Version,          // Current version number
    string UserId,
    bool Enabled,            // Whether habit is enabled
    Guid? RoutineId,         // Owning routine (null for habits created before routines existed)
    int SortOrder,           // Position in the user's habit list
    bool Paused,             // No checks and not counted toward the plan's habit limit
    string? PictureKey,      // The habit's picture key; null when none was chosen
    Guid? ChallengeId = null, // Quest habit: its quest; null for personal habits
    string? StartsOn = null, // yyyy-MM-dd: a challenge habit's first date; null for personal habits
    string? EndsOn = null    // yyyy-MM-dd: a challenge habit's last date; null for personal habits
);

public record ReorderHabitsReq(
    string[] HabitIds        // Habit ids in their new order; habits left out follow in their current order
);

public record ReorderHabitsRes(
    string[] HabitIds        // The user's full habit order after the change
);

public record HabitVersionRes(
    Guid Id,                 // HabitVersion ID
    Guid HabitId,            // References main habit
    ushort Version,
    string Task,
    string[] DaysOfWeek,
    string? NotificationTime, // "HH:mm" or null
    string Stake,
    string Ratio,
    Guid? CharityId,         // Null for a habit without a money stake
    string Timezone,         // string (e.g. "Asia/Singapore", "America/New_York")
    string DeadlineTime,     // Always "23:59": the day ends at local midnight (kept for old app builds)
    string? HabitTime,       // "HH:mm" or null
    string? PictureKey,      // The habit's picture key (same on every version); null when none was chosen
    Guid? ChallengeId = null, // Quest habit: its quest; null for personal habits
    string? StartsOn = null, // yyyy-MM-dd: a challenge habit's first date; null for personal habits
    string? EndsOn = null    // yyyy-MM-dd: a challenge habit's last date; null for personal habits
);

public record MarkDailyFailuresCronRes(
    int TotalMarked
);

public record CompleteHabitReq(
    string? Notes            // Optional notes
);

public record SkipHabitReq(
    string? Notes
);

public record HabitExecutionRes(
    Guid Id,                 // Execution ID
    Guid HabitVersionId,     // References habit version
    string Date,             // Execution date
    string Status,           // one of: "succeeded", "failed", "vacation", "skip", "frozen"
    string? CompletedAt,     // When completed (if applicable)
    string? Notes,           // Optional notes
    bool PaymentProcessed,   // Penalty payment status
    string? SettledBy = null // Complete only: the proof plugin key that completed the day ("manual", "run", "adopted", ...). An open set
);

// A habit's check of one local day.
public record HabitCheckRes(
    string HabitId,
    string Date,             // local date, yyyy-MM-dd
    string Status            // one of: "pending", "done", "missed", "skipped", "frozen", "vacation"
);

public record SearchHabitQuery(
  Guid? Id,
  string? UserId,
  string? Task,
  bool? Enabled,
  int? Limit,
  int? Skip);

public record SearchHabitExecutionQuery(
  Guid? Id,
  string? Date,
  int? Limit,
  int? Skip);
