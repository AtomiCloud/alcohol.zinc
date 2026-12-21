using CSharp_Result;
using Domain.Challenge;
using Domain.Entitlement;

namespace Domain.Circle;

// Joining a circle, and optionally one of its challenges, in one transaction.
// RequireMember: the challenge-only join of someone already in the circle.
public record JoinCommand
{
  public required string UserId { get; init; }
  public required Guid CircleId { get; init; }
  public Guid? InviteId { get; init; }
  public Guid? ChallengeId { get; init; }
  public ChallengeHabitChoice? Habit { get; init; }
  public Quota? Slots { get; init; }
  public bool RequireMember { get; init; }
  public required DateTime NowUtc { get; init; }
}

public record JoinOutcome(Guid CircleId, Guid? ChallengeId, Guid? HabitId);

public interface ICircleRepository
{
  // Creates the circle with its owner as the first member.
  Task<Result<CirclePrincipal>> Create(string ownerUserId, CircleRecord record);

  // Live (not archived) circles only.
  Task<Result<Circle?>> Get(Guid id);

  // The user's live circles, newest first.
  Task<Result<List<Circle>>> Search(CircleSearch search);

  Task<Result<CirclePrincipal?>> Update(Guid id, CircleRecord record);

  // Pending invites for the given people. People already in the circle or already invited to it are
  // skipped (no duplicates). Returns only the new invites.
  Task<Result<List<CircleInvite>>> CreateInvites(Guid circleId, string inviterUserId, List<CircleInviteRecord> records,
    DateTime expiresAtUtc);

  Task<Result<CircleInvite?>> GetInvite(Guid inviteId);

  // Pending, unexpired invites: to the user (inviteeUserId) or of the circle (circleId).
  Task<Result<List<CircleInvite>>> ListPendingInvites(string? inviteeUserId, Guid? circleId, DateTime nowUtc);

  // Moves a pending invite to status; false when it was no longer pending.
  Task<Result<bool>> ResolveInvite(Guid inviteId, CircleInviteStatus status);

  // The circle's live link (not revoked, not expired) for that challenge (null: circle only).
  Task<Result<CircleLinkPrincipal?>> GetLiveLink(Guid circleId, Guid? challengeId, DateTime nowUtc);
  Task<Result<CircleLinkPrincipal>> CreateLink(Guid circleId, string code, CircleLinkRecord record, DateTime expiresAtUtc);

  // Revokes every live link of the circle at once; returns how many.
  Task<Result<int>> RevokeLinks(Guid circleId, DateTime nowUtc);
  Task<Result<CircleLinkPrincipal?>> GetLink(string code);

  // Under the circle's lock: adds the member (CircleFull past 10), accepts the invite, and with a
  // challenge, joins it and creates the member's challenge habit (JoinClosed, SlotsFull). Joining
  // twice returns the first result without a second habit.
  Task<Result<JoinOutcome>> Join(JoinCommand command);

  // Profile timezones of the given users (missing when they have none).
  Task<Result<Dictionary<string, string>>> ListTimezones(List<string> userIds);
}
