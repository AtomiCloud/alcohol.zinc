namespace App.Modules.Challenge.API.V1;

// See the "Friend quests API contract" artifact for the meaning of every field.

public record UserRefRes(string UserId, string Username);

// The member's own habit setup for a challenge. Same rules as CreateHabitReq.
public record ChallengeHabitReq(
  string Timezone,          // locked for the whole challenge
  string? HabitTime,        // "HH:mm" or null
  string? NotificationTime, // "HH:mm" or null
  string Stake,             // string decimal, "0" for no stake
  Guid? CharityId           // needed when Stake > 0
);

// Circles
public record CreateCircleReq(string Name, List<string>? InviteUserIds);
public record UpdateCircleReq(string Name);
public record InviteCircleReq(List<string> UserIds, Guid? ChallengeId);

public record TeamTodayRes(string Date, int Done, int Taking);

public record CircleChallengeRes(Guid Id, string Task, string Status, TeamTodayRes? Today);

public record CircleCardRes(Guid Id, string Name, UserRefRes Owner, int MemberCount, bool IsOwner,
  List<CircleChallengeRes> Challenges);

public record CircleInviteRes(Guid Id, Guid CircleId, string CircleName, UserRefRes Inviter, UserRefRes Invitee,
  Guid? ChallengeId, DateTime ExpiresAt);

public record CircleListRes(List<CircleInviteRes> Invites, List<CircleCardRes> Circles);

public record CircleMemberRes(UserRefRes User, string Role, DateTime JoinedAt);

public record PendingInviteRes(Guid Id, UserRefRes Invitee, Guid? ChallengeId, DateTime ExpiresAt);

public record ChallengeSummaryRes(Guid Id, string Task, string Status, string StartDate, string EndDate,
  int JoinedCount, bool IsParticipant, int? Together, int? ScheduledDays);

public record CircleChallengesRes(List<ChallengeSummaryRes> Upcoming, List<ChallengeSummaryRes> Active,
  List<ChallengeSummaryRes> Past);

public record CircleRes(Guid Id, string Name, UserRefRes Owner, bool IsOwner, List<CircleMemberRes> Members,
  List<PendingInviteRes> PendingInvites, CircleChallengesRes Challenges);

public record CircleInvitesRes(List<PendingInviteRes> Invites);

public record CircleLinkRes(string Code, string Url, Guid? ChallengeId, DateTime ExpiresAt);

public record LinkPreviewRes(string CircleName, DateTime ExpiresAt);

// Joining
public record JoinCircleRes(Guid Id, string Name, UserRefRes Owner, List<UserRefRes> Members, int MemberCount);

public record JoinChallengeRes(Guid Id, string Task, string[] DaysOfWeek, string StartDate, string EndDate, int Weeks,
  int Checks, DateTime JoinDeadline, List<UserRefRes> Participants, bool IsJoined);

public record SlotsRes(string Tier, int Used, int Limit, string? NextOpensOn);

public record JoinPreviewRes(Guid? InviteId, string? Code, JoinCircleRes Circle, UserRefRes Inviter, bool IsMember,
  JoinChallengeRes? Challenge, SlotsRes Slots);

public record JoinChallengePartReq(Guid? ChallengeId, ChallengeHabitReq Habit);

public record JoinReq(Guid? InviteId, string? Code, JoinChallengePartReq? Challenge);

public record JoinRes(Guid CircleId, Guid? ChallengeId, Guid? HabitId);

// Challenges
public record CreateChallengeReq(
  Guid CircleId,
  string Task,
  string[] DaysOfWeek,
  string StartDate, // yyyy-MM-dd
  int Weeks,        // 1, 2, 4 or 8
  List<string> TeamUserIds,
  bool OpenToLink,
  ChallengeHabitReq Habit
);

public record JoinChallengeReq(ChallengeHabitReq Habit);

public record MuteReq(bool Muted);

public record NudgeReq(string TargetUserId);

public record NudgeRes(string Delivery);

public record StreakRes(int Current, int Best, string? ConfirmedThrough);

public record MeRes(string Status, Guid? HabitId, string Timezone, int GraceLeft, bool Muted, string Today,
  string TodayStatus, string? OpenCheckDate, DateTime? SlotOpensAt);

public record MemberDayRes(UserRefRes User, string Status, bool Nudged, bool CanNudge, string? NudgeDelivery);

public record TeamDayRes(string Date, int Done, int Taking, List<MemberDayRes> Members, string Message);

public record WaitingDateRes(string Date, int WaitingFor);

public record ParticipantRes(UserRefRes User, string Status);

public record ChallengeRes(
  Guid Id, Guid CircleId, string CircleName, UserRefRes Host, string Task, string[] DaysOfWeek,
  string StartDate, string EndDate, int Weeks, int Checks, DateTime JoinDeadline, bool OpenToLink, string Status,
  StreakRes Streak, MeRes Me, TeamDayRes? Day, List<WaitingDateRes> WaitingDates, List<ParticipantRes> Participants);

public record HistoryMemberRes(UserRefRes User, string Status);

public record HistoryDateRes(string Date, string Result, int? StreakAfter, bool? MyGraceUsed,
  List<HistoryMemberRes> Members);

public record HistoryRes(List<HistoryDateRes> Dates);

public record ChallengeSlotsRes(string Tier, int Used, int Limit, string? NextOpensOn, PersonalSlotsRes Personal);

public record PersonalSlotsRes(int Used, int? Limit);

// Push devices
public record RegisterDeviceReq(string Token, string Platform);
