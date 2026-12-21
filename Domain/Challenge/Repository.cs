using CSharp_Result;
using Domain.Check;
using Domain.Entitlement;

namespace Domain.Challenge;

public record CreateChallengeCommand
{
  public required Guid CircleId { get; init; }
  public required string HostUserId { get; init; }
  public required ChallengeRecord Record { get; init; }
  public required DateTime JoinDeadlineUtc { get; init; }
  public required ChallengeHabitChoice HostHabit { get; init; }
  public required List<string> TeamUserIds { get; init; }
  public required Quota Slots { get; init; }
}

// A member's check on a challenge date, with what decides when it is final.
public record ChallengeCheck(Guid HabitId, DateOnly Date, CheckStatus Status, DateTime OpensAtUtc, DateTime DeadlineUtc,
  string? ProofKey);

// A held challenge slot and what decides when it is released.
public record HeldSlot(Guid ChallengeId, string UserId, Guid? HabitId, ChallengeStatus ChallengeStatus,
  ParticipantStatus Status, DateOnly? EndsOn, string? Timezone, string? ProofKey, bool HasPendingCheck);

// The results of confirming dates: the new streak, each date, and whose grace days were used.
public record ConfirmDays(Guid ChallengeId, ChallengeStreak Streak, List<DayVerdict> Days, ChallengeStatus Status);

public interface IChallengeRepository
{
  // Creates the challenge, the host's participation and challenge habit (SlotsFull past the quota)
  // and an Invited participation for each team member.
  Task<Result<ChallengePrincipal>> Create(CreateChallengeCommand command);

  Task<Result<Challenge?>> Get(Guid id);

  // Challenges of the circles the user belongs to (or of one circle), newest first.
  Task<Result<List<Challenge>>> Search(ChallengeSearch search);

  // Invited participations for circle members (people already taking part are skipped).
  // Returns the ones added.
  Task<Result<List<string>>> AddInvited(Guid challengeId, List<string> userIds);

  // Participation changes that need no habit: Invited -> Declined, mute.
  Task<Result<bool>> SetStatus(Guid challengeId, string userId, ParticipantStatus from, ParticipantStatus to);
  Task<Result<bool>> SetMuted(Guid challengeId, string userId, bool muted);

  // Before the deadline: Joined -> Withdrawn, deletes the habit and releases the slot.
  Task<Result<bool>> Withdraw(Guid challengeId, string userId);

  // Status -> Cancelled: deletes every member's habit, releases slots, cancels pending invites.
  Task<Result<bool>> Cancel(Guid challengeId, DateTime nowUtc);

  // Upcoming -> Active once joining closes.
  Task<Result<bool>> Activate(Guid challengeId);

  // Upcoming challenges whose join deadline passed, and Active ones (to confirm dates).
  Task<Result<List<Challenge>>> ListDue(DateTime nowUtc);

  // The members' checks between from and to.
  Task<Result<List<ChallengeCheck>>> ListChecks(List<Guid> habitIds, DateOnly from, DateOnly to);

  // Saves confirmed dates, the streak, used grace days and the status, unless another worker
  // confirmed them first (false).
  Task<Result<bool>> Confirm(ConfirmDays confirm, DateTime nowUtc);

  Task<Result<List<ChallengeDayPrincipal>>> ListDays(Guid challengeId);

  // Slots still held: by user (null: everyone's, for the release job).
  Task<Result<List<HeldSlot>>> ListHeldSlots(string? userId);
  Task<Result<int>> ReleaseSlots(List<(Guid ChallengeId, string UserId)> slots, DateTime nowUtc);

  // One nudge per person per date: false when someone already nudged them.
  Task<Result<bool>> CreateNudge(ChallengeNudgePrincipal nudge);
  Task<Result<List<ChallengeNudgePrincipal>>> ListNudges(Guid challengeId, DateOnly from, DateOnly to);

  // The participant who owns the habit, with their challenge (null for personal habits).
  Task<Result<Challenge?>> GetByHabit(Guid habitId);
}
