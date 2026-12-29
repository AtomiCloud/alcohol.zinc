using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;

namespace App.Modules.Challenge.Data;

// A friend quest. Deleted with its host's account only through its members (cascades).
public class ChallengeData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(128)]
  public required string HostUserId { get; set; }
  public virtual UserData? Host { get; set; }

  [MaxLength(64)]
  public required string Name { get; set; }

  [MaxLength(32)]
  public string? Cover { get; set; }

  [MaxLength(256)]
  public required string Habit { get; set; }

  public decimal? GoalAmount { get; set; }

  [MaxLength(24)]
  public string? GoalUnit { get; set; }

  [MaxLength(16)]
  public string? Activity { get; set; }

  // The display task, e.g. "Walk 20 min" (also the members' habit task).
  [MaxLength(256)]
  public required string Task { get; set; }
  public required string[] DaysOfWeek { get; set; }
  public int LengthDays { get; set; }
  public bool AllowNfc { get; set; }
  public bool AllowStrava { get; set; }
  public bool AutoLetIn { get; set; } = true;
  public bool AllowGrace { get; set; } = true;

  public int Status { get; set; }
  public DateOnly? StartDate { get; set; }

  // The group streak counts confirmed dates only.
  public int CurrentStreak { get; set; }
  public int BestStreak { get; set; }
  public DateOnly? ConfirmedThrough { get; set; }

  public Guid? PreviousId { get; set; }
  public Guid? NextId { get; set; }

  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

  public virtual ICollection<ChallengeParticipantData> Participants { get; set; } = [];
}

// One row per person in a quest or asking to join it (unique on quest and user).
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
  public required string Timezone { get; set; }

  public bool Muted { get; set; }

  // Strava consent for this quest (null: not asked).
  public bool? ShareDone { get; set; }
  public decimal? OwnGoal { get; set; }

  // The member's first quest date and the date they left.
  public DateOnly? StartsOn { get; set; }
  public DateOnly? LeftOn { get; set; }

  [MaxLength(128)]
  public string? InvitedByUserId { get; set; }

  public DateTime JoinedAtUtc { get; set; } = DateTime.UtcNow;
}

// A confirmed date (unique on quest and date).
public class ChallengeDayData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid ChallengeId { get; set; }
  public virtual ChallengeData? Challenge { get; set; }

  public DateOnly Date { get; set; }
  public int Result { get; set; }
  public int StreakAfter { get; set; }

  // The group's grace days this date used (each covers one miss).
  public int GraceUsed { get; set; }
  public DateTime ConfirmedAtUtc { get; set; } = DateTime.UtcNow;
}

// One nudge per person per quest date, whoever sends it (unique on quest, target and date).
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

// A member's share link: <Quest:LinkBase>{Code}.
public class ChallengeLinkData
{
  [Key, MaxLength(32)]
  public required string Code { get; set; }

  public required Guid ChallengeId { get; set; }
  public virtual ChallengeData? Challenge { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
  public DateTime ExpiresAtUtc { get; set; }
}

// A quest push waiting to go out, or sent (unique on DedupeKey). Kept 30 days.
public class QuestPushData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  [MaxLength(32)]
  public required string Kind { get; set; }

  public Guid? ChallengeId { get; set; }
  public DateOnly? Date { get; set; }

  [MaxLength(128)]
  public string? ActorUserId { get; set; }

  [MaxLength(64)]
  public required string Timezone { get; set; }

  [MaxLength(256)]
  public required string DedupeKey { get; set; }

  public DateTime NotBeforeUtc { get; set; }
  public int Status { get; set; }
  public bool Buzzed { get; set; }
  public int Retries { get; set; }
  public DateTime? ClaimedUntilUtc { get; set; } // a worker is sending it until then
  public Guid? ClaimToken { get; set; } // which claim that is; a worker whose claim was taken over writes nothing
  public DateTime? SentAtUtc { get; set; }
  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

// A friend asked straight from the invite sheet. Unique on (ChallengeId, ToUserId).
public class ChallengeAskData
{
  [Key]
  public Guid Id { get; set; }

  public required Guid ChallengeId { get; set; }
  public virtual ChallengeData? Challenge { get; set; }

  [MaxLength(128)]
  public required string FromUserId { get; set; }
  public virtual UserData? FromUser { get; set; }

  [MaxLength(128)]
  public required string ToUserId { get; set; }
  public virtual UserData? ToUser { get; set; }

  [MaxLength(32)]
  public required string Code { get; set; }

  public DateTime AskedAtUtc { get; set; }
  public DateTime ExpiresAtUtc { get; set; }
  public int Status { get; set; }
}
