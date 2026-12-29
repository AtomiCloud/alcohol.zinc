namespace Domain.Check;

// One check per scheduled habit per local date. Created ahead as Pending by the
// scheduler (or on demand), settled exactly once. Its settled outcome is stored
// as the HabitExecution it links to, so streaks/penalties keep reading executions.
public enum CheckStatus
{
  Pending,
  Done,
  Missed,
  Skipped,
  Frozen,
  Vacation
}

public record CheckRecord
{
  public required DateOnly LocalDate { get; init; }
  public required string Timezone { get; init; }
  public required DateTime OpensAtUtc { get; init; }
  public required DateTime DeadlineUtc { get; init; }
  public required CheckStatus Status { get; init; }
  public DateTime? SettledAtUtc { get; init; }
  public string? SettledBy { get; init; }
  public Guid? ExecutionId { get; init; }
}

// A settled day (any status but Pending), with the execution it recorded, if any.
public record SettledDay(CheckPrincipal Check, Habit.HabitExecutionPrincipal? Execution);

public record CheckPrincipal
{
  public required Guid Id { get; init; }
  public required Guid HabitId { get; init; }
  public required CheckRecord Record { get; init; }
}

// What the scheduler needs to know about an enabled habit to open and close its checks.
// Timezone is the user's timezone (Configuration), falling back to the habit version's.
// ProofKey is the habit's bound proof plugin (null: only the always-bound ones). SortTime
// (habit time, else reminder time; null sorts last) then SortOrder (the user's habit order)
// order the habits of one day.
public record SchedulableHabit(
  Guid HabitId,
  string UserId,
  Guid VersionId,
  string[] DaysOfWeek,
  string Timezone,
  string? ProofKey = null,
  TimeOnly? SortTime = null,
  int SortOrder = 0,
  DateOnly? StartsOn = null,
  DateOnly? EndsOn = null)
{
  // A challenge habit is scheduled only from StartsOn to EndsOn.
  public bool IsScheduledOn(DateOnly date) =>
    (StartsOn == null || date >= StartsOn) && (EndsOn == null || date <= EndsOn)
    && DaysOfWeek.Any(d => string.Equals(d, date.DayOfWeek.ToString(), StringComparison.OrdinalIgnoreCase));
}

public enum EvidenceVerdict
{
  Passed,
  Failed
}

// What a proof plugin reports. (HabitId, ProofKey, ExternalId) is the idempotency key.
public record Evidence
{
  public required string ProofKey { get; init; }
  public required string ExternalId { get; init; }
  public required EvidenceVerdict Verdict { get; init; }
  public required DateTime OccurredAtUtc { get; init; }
  public string? Data { get; init; }
  public string? Notes { get; init; }
}

public record SettleCheck
{
  public required Guid CheckId { get; init; }
  public required Guid HabitVersionId { get; init; }
  public required string UserId { get; init; }
  public required CheckStatus Status { get; init; }
  public required string SettledBy { get; init; }
  public required DateTime SettledAtUtc { get; init; }
  public DateTime? CompletedAtUtc { get; init; }
  public string? Notes { get; init; }
  public Evidence? Evidence { get; init; }

  // A user's skip: Settle counts the month's skips against this limit before writing one.
  public SkipQuota? SkipQuota { get; init; }

  // The plan on the day the habit was due, saved on the outbox event for its stakes.
  public string? Tier { get; init; }
}

// The monthly skip limit and the user's local month it counts in.
public record SkipQuota(Entitlement.Quota Quota, DateOnly MonthStart, DateOnly MonthEnd);

// The user tried to change a check whose day has settled.
public class CheckDayLockedException(DateOnly localDate)
  : Exception($"The day {localDate:yyyy-MM-dd} has settled and can no longer change")
{
  public DateOnly LocalDate { get; } = localDate;
}

// Nothing of the habit is open to complete or skip now. Status is the day that covers now when it
// already settled (Done, Missed, Skipped, Frozen or Vacation); null when no day covers now
// (unscheduled, or over).
public class CheckDayNotOpenException(CheckStatus? status)
  : Exception($"No day of this habit is open now (day status {status?.ToString() ?? "none"})")
{
  public CheckStatus? Status { get; } = status;
}

// The user tried to undo a check that wasn't completed by a tap in the app. SettledBy is
// "nfc" for a Done on a habit with an NFC tag.
public class CheckNotUndoableException(CheckStatus status, string? settledBy)
  : Exception($"Only a completion tapped in the app can be undone (status {status}, by {settledBy})")
{
  public CheckStatus Status { get; } = status;
  public string? SettledBy { get; } = settledBy;
}

// A check settled by the scheduler or by a timezone change (Missed, Frozen or Vacation).
public record SettledCheck(Guid HabitId, DateOnly LocalDate, CheckStatus Status);

// Outbox row written in the same transaction as the settle.
public record CheckEventPrincipal
{
  public required Guid Id { get; init; }
  public required Guid CheckId { get; init; }
  public required Guid HabitId { get; init; }
  public required string UserId { get; init; }
  public required CheckStatus Outcome { get; init; }
  public Guid? ExecutionId { get; init; }
  public required int Attempts { get; init; }

  // The plan on the day the habit was due; null for events written before it was saved.
  public string? Tier { get; init; }
}
