using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;

namespace App.Modules.Challenge.Data;

// A circle. Archived when its last member leaves; deleted with its owner only through members.
public class CircleData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(64)]
  public required string Name { get; set; }

  [MaxLength(128)]
  public required string OwnerUserId { get; set; }
  public virtual UserData? Owner { get; set; }

  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
  public DateTime? ArchivedAtUtc { get; set; }

  public virtual ICollection<CircleMemberData> Members { get; set; } = [];
}

// One row per member (unique on circle and user).
public class CircleMemberData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid CircleId { get; set; }
  public virtual CircleData? Circle { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  public DateTime JoinedAtUtc { get; set; } = DateTime.UtcNow;
}

// A direct invite. At most one pending invite per circle and invitee.
public class CircleInviteData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid CircleId { get; set; }
  public virtual CircleData? Circle { get; set; }

  [MaxLength(128)]
  public required string InviterUserId { get; set; }
  public virtual UserData? Inviter { get; set; }

  [MaxLength(128)]
  public required string InviteeUserId { get; set; }
  public virtual UserData? Invitee { get; set; }

  public Guid? ChallengeId { get; set; }

  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
  public DateTime ExpiresAtUtc { get; set; }
  public int Status { get; set; }
  public DateTime? ResolvedAtUtc { get; set; }
}

// The owner's link: lazytax.club/c/{Code}.
public class CircleLinkData
{
  [Key, MaxLength(32)]
  public required string Code { get; set; }

  public required Guid CircleId { get; set; }
  public virtual CircleData? Circle { get; set; }

  public Guid? ChallengeId { get; set; }
  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
  public DateTime ExpiresAtUtc { get; set; }
  public DateTime? RevokedAtUtc { get; set; }
}

public class ChallengeData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid CircleId { get; set; }
  public virtual CircleData? Circle { get; set; }

  [MaxLength(128)]
  public required string HostUserId { get; set; }
  public virtual UserData? Host { get; set; }

  [MaxLength(256)]
  public required string Task { get; set; }
  public required string[] DaysOfWeek { get; set; }
  public DateOnly StartDate { get; set; }
  public int Weeks { get; set; }
  public bool OpenToLink { get; set; }

  public DateTime JoinDeadlineUtc { get; set; }
  public int Status { get; set; }

  // The team streak counts confirmed dates only; Best is what every screen shows.
  public int CurrentStreak { get; set; }
  public int BestStreak { get; set; }
  public DateOnly? ConfirmedThrough { get; set; }
  public DateOnly? EndedOn { get; set; }

  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

  public virtual ICollection<ChallengeParticipantData> Participants { get; set; } = [];
}

// One row per person asked or taking part (unique on challenge and user).
public class ChallengeParticipantData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid ChallengeId { get; set; }
  public virtual ChallengeData? Challenge { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  public int Status { get; set; }
  public Guid? HabitId { get; set; }

  [MaxLength(64)]
  public string? Timezone { get; set; }

  public bool Muted { get; set; }
  public DateTime InvitedAtUtc { get; set; } = DateTime.UtcNow;
  public DateTime? JoinedAtUtc { get; set; }
  public DateOnly? GraceUsedOn { get; set; }

  // Null while the person holds a challenge slot (from joining until their last check is final).
  public DateTime? SlotReleasedAtUtc { get; set; }
}

// A confirmed date (unique on challenge and date).
public class ChallengeDayData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid ChallengeId { get; set; }
  public virtual ChallengeData? Challenge { get; set; }

  public DateOnly Date { get; set; }
  public int Result { get; set; }
  public int StreakAfter { get; set; }
  public DateTime ConfirmedAtUtc { get; set; } = DateTime.UtcNow;
}

// One nudge per person per challenge date, whoever sends it (unique on challenge, target and date).
public class ChallengeNudgeData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid ChallengeId { get; set; }
  public virtual ChallengeData? Challenge { get; set; }

  [MaxLength(128)]
  public required string TargetUserId { get; set; }
  public virtual UserData? Target { get; set; }

  [MaxLength(128)]
  public required string SenderUserId { get; set; }
  public virtual UserData? Sender { get; set; }

  public DateOnly Date { get; set; }
  public int Delivery { get; set; }
  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
