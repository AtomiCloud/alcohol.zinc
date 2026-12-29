using Domain.Charity;
using Domain.User;
using NodaMoney;

namespace Domain.Habit
{
    // Main habit entity - stable identifier with current version pointer
    public record HabitRecord
    {
        public required ushort Version { get; init; }  // Current version pointer
        public int SortOrder { get; init; }            // Position in the user's habit list; set by the repository
        public required bool Enabled { get; init; }   // User can enable/disable habit
        public Guid? RoutineId { get; init; }          // Owning routine (null only for rows written before routines existed)
        public DateTime CreatedAt { get; init; }       // Set by the repository; "oldest" habits keep their place on a downgrade
        public bool Paused { get; init; }              // No checks and not counted toward the habit limit; set by the repository
        // The habit's picture, a key the app maps to a bundled illustration (unknown keys show its default).
        // On the habit, not the version, so an edit keeps it and past days show it. Null: none chosen yet.
        public string? PictureKey { get; init; }

        // A quest (challenge) habit: checks only from StartsOn to EndsOn, in its own (locked) timezone.
        // Quests are free and unlimited: it never counts toward HabitsMax and is never paused by a plan
        // drop. Set by the challenge repository; null for personal habits.
        public Guid? ChallengeId { get; init; }
        public DateOnly? StartsOn { get; init; }
        public DateOnly? EndsOn { get; init; }
    }

    public record HabitPrincipal
    {
        public required Guid Id { get; init; }
        public required string UserId { get; init; }
        public required HabitRecord Record { get; init; }
    }

    public record Habit
    {
        public required HabitPrincipal Principal { get; init; }
        public required UserPrincipal User { get; init; }
    }

    // Habit version details - versioned blueprint configuration
    public record HabitVersionRecord
    {
        // Null for a habit without a money stake; a stake above 0 needs a charity.
        public required Guid? CharityId { get; init; }
        public required string Task { get; init; }
        public required string[] DaysOfWeek { get; init; }
        public TimeOnly? HabitTime { get; init; }           // when the user plans to do it (local)
        public TimeOnly? NotificationTime { get; init; }    // phone reminder only
        public required Money Stake { get; init; }
        public required decimal Ratio { get; init; }
        public required string Timezone { get; init; }
    }

    public record HabitVersionPrincipal
    {
        public required Guid Id { get; init; }
        public required Guid HabitId { get; init; }
        public required ushort Version { get; init; }
        public required HabitVersionRecord Record { get; init; }
    }

    public record HabitVersion
    {
        public required HabitVersionPrincipal Principal { get; init; }
        public required CharityPrincipal Charity { get; init; }
    }

    // Habit Execution Models (Daily Instances)
    public record HabitExecutionRecord
    {
        public required DateOnly Date { get; init; }
        public required ExecutionStatus Status { get; init; }
        public DateTime? CompletedAt { get; init; }
        public string? Notes { get; init; }
    }

    public record HabitExecutionPrincipal
    {
        public required Guid Id { get; init; }
        public required Guid HabitVersionId { get; init; }  // References specific habit version
        public required HabitExecutionRecord Record { get; init; }
    }

    // A completed day and the key of the proof plugin that settled it ("manual", "run", ...,
    // or "adopted" for a day settled before checks existed). Null for a day with no record of it.
    public record CompletedHabit(HabitExecutionPrincipal Execution, string? SettledBy);

    public record HabitExecution
    {
        public required HabitExecutionPrincipal Principal { get; init; }
        public required HabitVersionPrincipal HabitVersion { get; init; }  // The habit version active when created
    }

    public enum ExecutionStatus
    {
        Skipped,
        Completed,  // User marked as done
        Failed,     // End-of-day passed without completion
        Freeze,
        Vacation
    }

    public record HabitExecutionSearch
    {
      public Guid? Id { get; init; }
      public DateOnly? Date { get; init; }
      public int Limit { get; init; }
      public int Skip { get; init; }
    }

    public record HabitSearch
    {
      public Guid? Id { get; init; }
      public string? UserId { get; init; }
      public string? Task { get; init; }
      public bool? Enabled { get; init; }
      public int Limit { get; init; }
      public int Skip { get; init; }
    }
}
