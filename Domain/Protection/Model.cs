using CSharp_Result;
using Domain.Check;
using Domain.Subscription;

namespace Domain.Protection;

public record UserProtectionRecord
{
  public required int FreezeCurrent { get; init; }

  // Lifetime starter allowance already granted: 0, 3 or 5. Never lowered.
  public int StarterAllowanceClaimed { get; init; }

  // First Sunday (user-local) whose week can earn a freeze; null while the user has no paid plan.
  public DateOnly? EarningStartsOn { get; init; }

  // Last week (its Sunday) with a final weekly award row. Only moves forward.
  public DateOnly? LastEvaluatedWeek { get; init; }
}

public record UserProtectionPrincipal
{
  public required string UserId { get; init; }
  public required UserProtectionRecord Record { get; init; }
}

public static class FreezePolicies
{
  public const string StarterWeeklyV1 = "starter-weekly-v1";

  // Plan cap key for the V2 hard cap, which is also the one-time starter allowance.
  public const string StarterFreezesKey = "ent.freeze.starter";
}

// A user's freeze balance after it was cut to their current cap. Policy is the active freeze
// policy (StarterWeeklyV1), or null for the legacy one.
public record FreezeBalance(int Balance, int Cap, string? Policy = null);

// What the user's locked transaction read before deciding.
public record ProtectionSnapshot(
  string UserId,
  UserProtectionRecord Protection,
  UserSubscriptionPrincipal? Subscription,
  string? Timezone,
  bool PolicyActive,
  DateTime NowUtc);

// The state reconciliation commits, and a one-time inbox notice to post with it.
public record ProtectionChange(UserProtectionRecord Protection, int Cap, FreezeNotice? Notice);

public record FreezeNotice(string DedupeKey, string Title, string Body, string Data);

public enum FreezeWeekOutcome : byte
{
  Earned = 1,
  AtCap = 2,
  NotPerfect = 3,
  Ineligible = 4
}

// The recorded checks of one user's week, across all their habits (deleted ones included).
public record WeekCounts(int Done, int Vacation, int Missed, int Skipped, int Frozen, int Pending,
  DateTime? LastDeadlineUtc);

public record WeekDecision(FreezeWeekOutcome Outcome, int Amount);

public enum WeekStep
{
  NoWeekDue,   // nothing to evaluate yet (no earning start, or the next week hasn't ended)
  Deferred,    // the week ended but isn't final yet (pending checks, settlement not over)
  Recorded     // a final award row was written
}

public record WeekStepResult(WeekStep Step, DateOnly? WeekStart = null, FreezeWeekOutcome? Outcome = null,
  int Amount = 0);

// One user's pass: freezes credited, final weeks recorded, and whether weeks are left for later.
public record FreezeRunResult(int Credited, int WeeksRecorded, bool Deferred, bool BacklogLeft);

// How a day of the user's current week counts toward the perfect-week freeze (StarterWeeklyRules).
public enum PerfectDayState
{
  Rest,       // no check that day and none still to come
  Pending,    // a check is still open, or a scheduled day hasn't happened yet
  Perfect,    // every check Done or Vacation
  NotPerfect  // a Skip, Freeze or Miss: the week can no longer earn
}

// The user's recorded checks of one local date with one status.
public record DayStatusCount(DateOnly Date, CheckStatus Status, int Count);

public record PerfectWeekDay(DateOnly Date, PerfectDayState State);

// The caller's current Sunday–Saturday week. Eligible: a paid plan, so a perfect week can earn.
// EarnsThisWeek: starter-weekly-v1 is active and this week is on or after the user's earning start.
public record PerfectWeek(DateOnly WeekStart, DateOnly Today, List<PerfectWeekDay> Days, PerfectDayState Week,
  bool Eligible, bool EarnsThisWeek, FreezeBalance Balance);

public interface IPerfectWeekService
{
  Task<Result<PerfectWeek>> Get(string userId, DateTime nowUtc);
}
