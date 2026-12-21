using App.Modules.Users.Data;
using Domain.Challenge;
using Domain.Circle;
using Domain.Friend;

namespace App.Modules.Challenge.Data;

public static class ChallengeMapper
{
  public static FriendUser ToFriendUser(this UserData u) => new(u.Id, u.Username);

  // Circle
  public static CircleData ToData(this CircleRecord record, string ownerUserId) =>
    new() { Name = record.Name, OwnerUserId = ownerUserId };

  public static CircleData ToData(this CircleData data, CircleRecord record)
  {
    data.Name = record.Name;
    return data;
  }

  public static CircleRecord ToRecord(this CircleData data) => new() { Name = data.Name };

  public static CirclePrincipal ToPrincipal(this CircleData data) => new()
  {
    Id = data.Id,
    OwnerUserId = data.OwnerUserId,
    CreatedAtUtc = DateTime.SpecifyKind(data.CreatedAtUtc, DateTimeKind.Utc),
    ArchivedAtUtc = data.ArchivedAtUtc,
    Record = data.ToRecord(),
  };

  // Needs Owner and Members (with User) loaded.
  public static Circle ToDomain(this CircleData data) => new()
  {
    Principal = data.ToPrincipal(),
    Owner = data.Owner!.ToFriendUser(),
    Members = data.Members
      .OrderBy(m => m.UserId == data.OwnerUserId ? 0 : 1).ThenBy(m => m.JoinedAtUtc).ThenBy(m => m.UserId)
      .Select(m => new CircleMemberPrincipal(m.CircleId, m.User!.ToFriendUser(),
        DateTime.SpecifyKind(m.JoinedAtUtc, DateTimeKind.Utc)))
      .ToList(),
  };

  // Invite
  public static CircleInviteData ToData(this CircleInviteRecord record, Guid circleId, string inviterUserId,
    DateTime expiresAtUtc) => new()
  {
    CircleId = circleId,
    InviterUserId = inviterUserId,
    InviteeUserId = record.InviteeUserId,
    ChallengeId = record.ChallengeId,
    ExpiresAtUtc = expiresAtUtc,
    Status = (int)CircleInviteStatus.Pending,
  };

  public static CircleInviteRecord ToRecord(this CircleInviteData data) =>
    new() { InviteeUserId = data.InviteeUserId, ChallengeId = data.ChallengeId };

  public static CircleInvitePrincipal ToPrincipal(this CircleInviteData data) => new()
  {
    Id = data.Id,
    CircleId = data.CircleId,
    InviterUserId = data.InviterUserId,
    CreatedAtUtc = DateTime.SpecifyKind(data.CreatedAtUtc, DateTimeKind.Utc),
    ExpiresAtUtc = DateTime.SpecifyKind(data.ExpiresAtUtc, DateTimeKind.Utc),
    Status = (CircleInviteStatus)data.Status,
    Record = data.ToRecord(),
  };

  // Needs Circle, Inviter and Invitee loaded.
  public static CircleInvite ToDomain(this CircleInviteData data) => new()
  {
    Principal = data.ToPrincipal(),
    Inviter = data.Inviter!.ToFriendUser(),
    Invitee = data.Invitee!.ToFriendUser(),
    CircleName = data.Circle!.Name,
  };

  // Link
  public static CircleLinkData ToData(this CircleLinkRecord record, Guid circleId, string code, DateTime expiresAtUtc) =>
    new() { Code = code, CircleId = circleId, ChallengeId = record.ChallengeId, ExpiresAtUtc = expiresAtUtc };

  public static CircleLinkRecord ToRecord(this CircleLinkData data) => new() { ChallengeId = data.ChallengeId };

  public static CircleLinkPrincipal ToPrincipal(this CircleLinkData data) => new()
  {
    Code = data.Code,
    CircleId = data.CircleId,
    CreatedAtUtc = DateTime.SpecifyKind(data.CreatedAtUtc, DateTimeKind.Utc),
    ExpiresAtUtc = DateTime.SpecifyKind(data.ExpiresAtUtc, DateTimeKind.Utc),
    RevokedAtUtc = data.RevokedAtUtc,
    Record = data.ToRecord(),
  };

  // Challenge
  public static ChallengeData ToData(this ChallengeRecord record, Guid circleId, string hostUserId,
    DateTime joinDeadlineUtc) => new()
  {
    CircleId = circleId,
    HostUserId = hostUserId,
    Task = record.Task,
    DaysOfWeek = record.DaysOfWeek,
    StartDate = record.StartDate,
    Weeks = record.Weeks,
    OpenToLink = record.OpenToLink,
    JoinDeadlineUtc = joinDeadlineUtc,
    Status = (int)ChallengeStatus.Upcoming,
  };

  public static ChallengeRecord ToRecord(this ChallengeData data) => new()
  {
    Task = data.Task,
    DaysOfWeek = data.DaysOfWeek,
    StartDate = data.StartDate,
    Weeks = data.Weeks,
    OpenToLink = data.OpenToLink,
  };

  public static ChallengePrincipal ToPrincipal(this ChallengeData data) => new()
  {
    Id = data.Id,
    CircleId = data.CircleId,
    HostUserId = data.HostUserId,
    CreatedAtUtc = DateTime.SpecifyKind(data.CreatedAtUtc, DateTimeKind.Utc),
    JoinDeadlineUtc = DateTime.SpecifyKind(data.JoinDeadlineUtc, DateTimeKind.Utc),
    Status = (ChallengeStatus)data.Status,
    Streak = new ChallengeStreak(data.CurrentStreak, data.BestStreak, data.ConfirmedThrough),
    EndedOn = data.EndedOn,
    Record = data.ToRecord(),
  };

  // Needs Circle, Host and Participants (with User) loaded.
  public static Domain.Challenge.Challenge ToDomain(this ChallengeData data) => new()
  {
    Principal = data.ToPrincipal(),
    CircleName = data.Circle!.Name,
    Host = data.Host!.ToFriendUser(),
    Participants = data.Participants
      .OrderBy(p => p.UserId == data.HostUserId ? 0 : 1).ThenBy(p => p.JoinedAtUtc ?? DateTime.MaxValue)
      .ThenBy(p => p.UserId)
      .Select(p => p.ToPrincipal()).ToList(),
  };

  // Participant
  public static ChallengeParticipantRecord ToRecord(this ChallengeParticipantData data) =>
    new() { Status = (ParticipantStatus)data.Status, Muted = data.Muted };

  // Needs User loaded.
  public static ChallengeParticipantPrincipal ToPrincipal(this ChallengeParticipantData data) => new()
  {
    ChallengeId = data.ChallengeId,
    User = data.User!.ToFriendUser(),
    HabitId = data.HabitId,
    Timezone = data.Timezone,
    JoinedAtUtc = data.JoinedAtUtc is { } j ? DateTime.SpecifyKind(j, DateTimeKind.Utc) : null,
    GraceUsedOn = data.GraceUsedOn,
    SlotReleasedAtUtc = data.SlotReleasedAtUtc,
    Record = data.ToRecord(),
  };

  public static ChallengeDayPrincipal ToPrincipal(this ChallengeDayData data) =>
    new(data.ChallengeId, data.Date, (DayResult)data.Result, data.StreakAfter,
      DateTime.SpecifyKind(data.ConfirmedAtUtc, DateTimeKind.Utc));

  public static ChallengeNudgeData ToData(this ChallengeNudgePrincipal n) => new()
  {
    ChallengeId = n.ChallengeId,
    TargetUserId = n.TargetUserId,
    SenderUserId = n.SenderUserId,
    Date = n.Date,
    Delivery = (int)n.Delivery,
    CreatedAtUtc = n.CreatedAtUtc,
  };

  public static ChallengeNudgePrincipal ToPrincipal(this ChallengeNudgeData d) =>
    new(d.ChallengeId, d.TargetUserId, d.Date, d.SenderUserId, (NudgeDelivery)d.Delivery,
      DateTime.SpecifyKind(d.CreatedAtUtc, DateTimeKind.Utc));
}
