using Domain.Friend;

namespace Domain.Challenge;

// One shared habit inside a circle. Task, days and dates lock when it is created.
public record ChallengeRecord
{
  public required string Task { get; init; }
  public required string[] DaysOfWeek { get; init; }
  public required DateOnly StartDate { get; init; }
  public required int Weeks { get; init; }
  public bool OpenToLink { get; init; }

  public DateOnly EndDate => StartDate.AddDays(7 * Weeks - 1);

  public bool IsScheduledOn(DateOnly date) =>
    date >= StartDate && date <= EndDate &&
    DaysOfWeek.Any(d => string.Equals(d, date.DayOfWeek.ToString(), StringComparison.OrdinalIgnoreCase));

  public IEnumerable<DateOnly> ScheduledDates()
  {
    for (var d = StartDate; d <= EndDate; d = d.AddDays(1))
      if (IsScheduledOn(d))
        yield return d;
  }
}

public enum ChallengeStatus
{
  Upcoming = 0, // joining open, not started
  Active = 1,
  Ended = 2,
  Cancelled = 3, // fewer than 2 joined by the deadline, or the host cancelled
}

// The team streak: only confirmed dates count. Best is the one number every screen shows.
public record ChallengeStreak(int Current, int Best, DateOnly? ConfirmedThrough);

public record ChallengePrincipal
{
  public required Guid Id { get; init; }
  public required Guid CircleId { get; init; }
  public required string HostUserId { get; init; }
  public required DateTime CreatedAtUtc { get; init; }
  public required DateTime JoinDeadlineUtc { get; init; }
  public required ChallengeStatus Status { get; init; }
  public required ChallengeStreak Streak { get; init; }

  // Early end (fewer than 2 people left): the last group date.
  public DateOnly? EndedOn { get; init; }
  public required ChallengeRecord Record { get; init; }
}

public enum ParticipantStatus
{
  Invited = 0,
  Joined = 1,
  Declined = 2,
  Withdrawn = 3,
  Left = 4,
  Removed = 5,
}

public record ChallengeParticipantRecord
{
  public required ParticipantStatus Status { get; init; }
  public bool Muted { get; init; }
}

public record ChallengeParticipantPrincipal
{
  public required Guid ChallengeId { get; init; }
  public required FriendUser User { get; init; }
  public Guid? HabitId { get; init; }

  // Locked for the challenge when joining.
  public string? Timezone { get; init; }
  public DateTime? JoinedAtUtc { get; init; }
  public DateOnly? GraceUsedOn { get; init; }
  public DateTime? SlotReleasedAtUtc { get; init; }
  public required ChallengeParticipantRecord Record { get; init; }

  public bool HasGrace => GraceUsedOn == null;
}

public record Challenge
{
  public required ChallengePrincipal Principal { get; init; }
  public required string CircleName { get; init; }
  public required FriendUser Host { get; init; }
  public required List<ChallengeParticipantPrincipal> Participants { get; init; }
}

// What happened to the team on one confirmed date.
public enum DayResult
{
  EveryoneFinished = 0,
  Held = 1,
  Reset = 2,
}

public record ChallengeDayPrincipal(Guid ChallengeId, DateOnly Date, DayResult Result, int StreakAfter,
  DateTime ConfirmedAtUtc);

// A member's check on one challenge date, as teammates may see it. Protected never says why.
public enum MemberDayStatus
{
  Waiting, // the day hasn't opened yet in their timezone
  Open,
  Done,
  Protected, // skip, freeze or vacation
  Missed,
  NotScheduled,
}

public record ChallengeSlots(string Tier, int Used, int Limit, DateOnly? NextOpensOn);

public enum NudgeDelivery
{
  Push,
  Held,
  Inbox,
}

public record ChallengeNudgePrincipal(Guid ChallengeId, string TargetUserId, DateOnly Date, string SenderUserId,
  NudgeDelivery Delivery, DateTime CreatedAtUtc);

// The habit setup a member chooses when joining. The timezone is locked for the challenge.
public record ChallengeHabitChoice
{
  public required string Timezone { get; init; }
  public TimeOnly? HabitTime { get; init; }
  public TimeOnly? NotificationTime { get; init; }
  public required decimal Stake { get; init; }
  public Guid? CharityId { get; init; }
}

public record ChallengeSearch
{
  public required string UserId { get; init; }
  public Guid? CircleId { get; init; }
  public int Limit { get; init; } = 100;
  public int Skip { get; init; }
}

public static class ChallengeRules
{
  public const int MinParticipants = 2;
  public static readonly int[] AllowedWeeks = [1, 2, 4, 8];
  public static readonly TimeSpan MinLeadTime = TimeSpan.FromHours(48);
  public static readonly TimeSpan JoinWindow = TimeSpan.FromDays(7);

  // The time zone whose midnight comes first: an open link must allow for anyone there.
  public const string EarliestTimezone = "Pacific/Kiritimati";
}
