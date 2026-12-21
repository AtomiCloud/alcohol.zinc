using Domain.Friend;

namespace Domain.Circle;

// A group of up to 10 people (owner included) who host challenges together. Members need not be
// friends, and unfriending never changes a circle.
public record CircleRecord
{
  public required string Name { get; init; }
}

public record CirclePrincipal
{
  public required Guid Id { get; init; }
  public required string OwnerUserId { get; init; }
  public required DateTime CreatedAtUtc { get; init; }
  public DateTime? ArchivedAtUtc { get; init; }
  public required CircleRecord Record { get; init; }
}

public record CircleMemberPrincipal(Guid CircleId, FriendUser User, DateTime JoinedAtUtc);

// Members are owner first, then by join time.
public record Circle
{
  public required CirclePrincipal Principal { get; init; }
  public required FriendUser Owner { get; init; }
  public required List<CircleMemberPrincipal> Members { get; init; }
}

public enum CircleInviteStatus
{
  Pending = 0,
  Accepted = 1,
  Declined = 2,
  Cancelled = 3,
}

// A direct invite from the owner. ChallengeId makes it combined: join the circle and that challenge.
public record CircleInviteRecord
{
  public required string InviteeUserId { get; init; }
  public Guid? ChallengeId { get; init; }
}

public record CircleInvitePrincipal
{
  public required Guid Id { get; init; }
  public required Guid CircleId { get; init; }
  public required string InviterUserId { get; init; }
  public required DateTime CreatedAtUtc { get; init; }
  public required DateTime ExpiresAtUtc { get; init; }
  public required CircleInviteStatus Status { get; init; }
  public required CircleInviteRecord Record { get; init; }
}

public record CircleInvite
{
  public required CircleInvitePrincipal Principal { get; init; }
  public required FriendUser Inviter { get; init; }
  public required FriendUser Invitee { get; init; }
  public required string CircleName { get; init; }
}

// The owner's link for people who aren't friends. One live link per circle; a reset revokes it.
public record CircleLinkRecord
{
  public Guid? ChallengeId { get; init; }
}

public record CircleLinkPrincipal
{
  public required string Code { get; init; }
  public required Guid CircleId { get; init; }
  public required DateTime CreatedAtUtc { get; init; }
  public required DateTime ExpiresAtUtc { get; init; }
  public DateTime? RevokedAtUtc { get; init; }
  public required CircleLinkRecord Record { get; init; }
}

// How a join reaches the circle: a direct invite or the owner's link.
public record JoinTicket(Guid? InviteId, string? Code);

// What the join screen and the join itself need to know about a ticket.
public record JoinTarget(Guid CircleId, Guid? ChallengeId, Guid? InviteId, string? Code, string InviterUserId);

public record CircleSearch
{
  public required string UserId { get; init; }
  public int Limit { get; init; } = 50;
  public int Skip { get; init; }
}

public static class CircleRules
{
  public const int MaxMembers = 10;
  public const int NameMaxLength = 64;
  public static readonly TimeSpan InviteLifetime = TimeSpan.FromDays(7);
}
