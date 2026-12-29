using App.Modules.Users.Data;
using Domain.Challenge;
using Domain.Friend;

namespace App.Modules.Challenge.Data;

public static class ChallengeMapper
{
  public static FriendUser ToFriendUser(this UserData u) => new(u.Id, u.Username);

  // Quest
  public static ChallengeData ToData(this ChallengeRecord record, string hostUserId) =>
    new ChallengeData
    {
      HostUserId = hostUserId, Name = record.Name, Habit = record.Habit, Task = record.Task,
      DaysOfWeek = record.DaysOfWeek, Status = (int)ChallengeStatus.Waiting,
    }.ToData(record);

  public static ChallengeData ToData(this ChallengeData data, ChallengeRecord record)
  {
    data.Name = record.Name;
    data.Cover = record.Cover;
    data.Habit = record.Habit;
    data.GoalAmount = record.GoalAmount;
    data.GoalUnit = record.GoalUnit;
    data.Activity = record.Activity;
    data.Task = record.Task;
    data.DaysOfWeek = record.DaysOfWeek;
    data.LengthDays = record.LengthDays;
    data.AllowNfc = record.AllowNfc;
    data.AllowStrava = record.AllowStrava;
    data.AutoLetIn = record.AutoLetIn;
    data.AllowGrace = record.AllowGrace;
    return data;
  }

  public static ChallengeRecord ToRecord(this ChallengeData data) => new()
  {
    Name = data.Name,
    Cover = data.Cover,
    Habit = data.Habit,
    GoalAmount = data.GoalAmount,
    GoalUnit = data.GoalUnit,
    Activity = data.Activity,
    DaysOfWeek = data.DaysOfWeek,
    LengthDays = data.LengthDays,
    AllowNfc = data.AllowNfc,
    AllowStrava = data.AllowStrava,
    AutoLetIn = data.AutoLetIn,
    AllowGrace = data.AllowGrace,
  };

  public static ChallengePrincipal ToPrincipal(this ChallengeData data) => new()
  {
    Id = data.Id,
    HostUserId = data.HostUserId,
    CreatedAtUtc = DateTime.SpecifyKind(data.CreatedAtUtc, DateTimeKind.Utc),
    Status = (ChallengeStatus)data.Status,
    Streak = new ChallengeStreak(data.CurrentStreak, data.BestStreak, data.ConfirmedThrough),
    StartDate = data.StartDate,
    PreviousId = data.PreviousId,
    NextId = data.NextId,
    Record = data.ToRecord(),
  };

  // Needs Host and Participants (with User) loaded.
  public static Domain.Challenge.Challenge ToDomain(this ChallengeData data) => new()
  {
    Principal = data.ToPrincipal(),
    Host = data.Host!.ToFriendUser(),
    Participants = data.Participants.OrderBy(p => p.JoinedAtUtc).ThenBy(p => p.UserId)
      .Select(p => p.ToPrincipal()).ToList(),
  };

  // Member
  public static ChallengeParticipantData ToData(this ChallengeParticipantData data, ChallengeParticipantRecord record)
  {
    data.Muted = record.Muted;
    data.ShareDone = record.ShareDone;
    data.OwnGoal = record.OwnGoal;
    return data;
  }

  public static ChallengeParticipantRecord ToRecord(this ChallengeParticipantData data) =>
    new() { Muted = data.Muted, ShareDone = data.ShareDone, OwnGoal = data.OwnGoal };

  // Needs User loaded.
  public static ChallengeParticipantPrincipal ToPrincipal(this ChallengeParticipantData data) => new()
  {
    ChallengeId = data.ChallengeId,
    User = data.User!.ToFriendUser(),
    Status = (ParticipantStatus)data.Status,
    HabitId = data.HabitId,
    Timezone = data.Timezone,
    JoinedAtUtc = DateTime.SpecifyKind(data.JoinedAtUtc, DateTimeKind.Utc),
    StartsOn = data.StartsOn,
    LeftOn = data.LeftOn,
    InvitedByUserId = data.InvitedByUserId,
    Record = data.ToRecord(),
  };

  public static ChallengeDayPrincipal ToPrincipal(this ChallengeDayData data) =>
    new(data.ChallengeId, data.Date, (DayResult)data.Result, data.StreakAfter, data.GraceUsed,
      DateTime.SpecifyKind(data.ConfirmedAtUtc, DateTimeKind.Utc));

  public static ChallengeNudgeData ToData(this ChallengeNudgePrincipal nudge) => new()
  {
    ChallengeId = nudge.ChallengeId,
    TargetUserId = nudge.TargetUserId,
    SenderUserId = nudge.SenderUserId,
    Date = nudge.Date,
    Delivery = (int)nudge.Delivery,
    CreatedAtUtc = DateTime.SpecifyKind(nudge.CreatedAtUtc, DateTimeKind.Utc),
  };

  public static ChallengeNudgePrincipal ToPrincipal(this ChallengeNudgeData data) =>
    new(data.ChallengeId, data.TargetUserId, data.Date, data.SenderUserId, (NudgeDelivery)data.Delivery,
      DateTime.SpecifyKind(data.CreatedAtUtc, DateTimeKind.Utc));

  public static ChallengeLinkData ToData(this ChallengeLinkPrincipal link) => new()
  {
    Code = link.Code,
    ChallengeId = link.ChallengeId,
    UserId = link.UserId,
    CreatedAtUtc = DateTime.SpecifyKind(link.CreatedAtUtc, DateTimeKind.Utc),
    ExpiresAtUtc = DateTime.SpecifyKind(link.ExpiresAtUtc, DateTimeKind.Utc),
  };

  public static ChallengeLinkPrincipal ToPrincipal(this ChallengeLinkData data) =>
    new(data.Code, data.ChallengeId, data.UserId, DateTime.SpecifyKind(data.CreatedAtUtc, DateTimeKind.Utc),
      DateTime.SpecifyKind(data.ExpiresAtUtc, DateTimeKind.Utc));

  // Asks
  public static ChallengeAskData ToData(this ChallengeAskRecord record) => new ChallengeAskData
  {
    ChallengeId = record.ChallengeId,
    FromUserId = record.FromUserId,
    ToUserId = record.ToUserId,
    Code = record.Code,
  }.ToData(record);

  // Asking again: a new asker, link and time; the identity (quest and friend) stays.
  public static ChallengeAskData ToData(this ChallengeAskData data, ChallengeAskRecord record)
  {
    data.FromUserId = record.FromUserId;
    data.Code = record.Code;
    data.AskedAtUtc = DateTime.SpecifyKind(record.AskedAtUtc, DateTimeKind.Utc);
    data.ExpiresAtUtc = DateTime.SpecifyKind(record.ExpiresAtUtc, DateTimeKind.Utc);
    data.Status = (int)record.Status;
    return data;
  }

  public static ChallengeAskRecord ToRecord(this ChallengeAskData data) =>
    new(data.ChallengeId, data.FromUserId, data.ToUserId, data.Code,
      DateTime.SpecifyKind(data.AskedAtUtc, DateTimeKind.Utc), DateTime.SpecifyKind(data.ExpiresAtUtc, DateTimeKind.Utc),
      (AskStatus)data.Status);

  public static ChallengeAskPrincipal ToPrincipal(this ChallengeAskData data) => new(data.Id, data.ToRecord());

  // Push
  public static QuestPushData ToData(this QuestPushRecord record) => new()
  {
    UserId = record.UserId,
    Kind = record.Kind,
    ChallengeId = record.ChallengeId,
    Date = record.Date,
    ActorUserId = record.ActorUserId,
    Timezone = record.Timezone,
    DedupeKey = record.DedupeKey,
    NotBeforeUtc = DateTime.SpecifyKind(record.NotBeforeUtc, DateTimeKind.Utc),
    Status = (int)QuestPushStatus.Pending,
  };

  public static QuestPushRecord ToRecord(this QuestPushData data) => new()
  {
    UserId = data.UserId,
    Kind = data.Kind,
    ChallengeId = data.ChallengeId,
    Date = data.Date,
    ActorUserId = data.ActorUserId,
    Timezone = data.Timezone,
    DedupeKey = data.DedupeKey,
    NotBeforeUtc = DateTime.SpecifyKind(data.NotBeforeUtc, DateTimeKind.Utc),
  };

  public static QuestPushPrincipal ToPrincipal(this QuestPushData data) => new()
  {
    Id = data.Id,
    Status = (QuestPushStatus)data.Status,
    SentAtUtc = data.SentAtUtc is { } s ? DateTime.SpecifyKind(s, DateTimeKind.Utc) : null,
    Buzzed = data.Buzzed,
    Retries = data.Retries,
    ClaimToken = data.ClaimToken,
    Record = data.ToRecord(),
  };
}
