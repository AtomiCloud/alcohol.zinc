namespace App.Modules.Challenge.API.V1;

// See the "Friend quest API" artifact for the meaning of every field. Dates are yyyy-MM-dd.

public record UserRefRes(string UserId, string Username);

public record CreateChallengeReq(
  string? Name,          // null or blank: named after its task, cut to fit (ChallengeRules.DefaultName)
  string? Cover,         // a habit picture key, as on a personal habit
  string Habit,          // any habit name the host types, like a personal habit
  decimal? GoalAmount,   // with GoalUnit, or both null
  string? GoalUnit,      // times, minutes, hours, pages, steps, glasses, km, mi, m, or any custom text
  string? Activity,      // run, walk, ride or swim (needed for Strava)
  string[] DaysOfWeek,
  int LengthDays,        // 3 to 365
  bool AllowNfc,
  bool AllowStrava,
  bool AutoLetIn,
  string Timezone,       // the host's, locked for the quest
  bool? ShareDone,       // the host's Strava consent, when AllowStrava
  bool? AllowGrace = null // grace days; on when not sent
);

public record UpdateChallengeReq(
  string Name,
  string? Cover,         // a habit picture key, as on a personal habit
  string Habit,
  decimal? GoalAmount,
  string? GoalUnit,
  string? Activity,
  string[] DaysOfWeek,
  int LengthDays,
  bool AllowNfc,
  bool AllowStrava,
  bool AutoLetIn,
  bool? AllowGrace = null // on when not sent
);

// Only the fields given change. ClearOwnGoal: back to the quest goal.
public record UpdateMeReq(bool? Muted, decimal? OwnGoal, bool? ClearOwnGoal, bool? ShareDone);

public record JoinReq(string Code, string Timezone, bool? ShareDone);

public record JoinRes(Guid ChallengeId, string Status, Guid? HabitId);

public record NudgeReq(string TargetUserId);

// "Ask friends" on the invite sheet: friends' user IDs, 1 to 50.
public record AskFriendsReq(List<string> UserIds);

public record AskFriendsRes(int Asked);

// "Mia asks you": join with Code, as through Mia's link.
public record QuestAskRes(Guid Id, string Code, UserRefRes From, QuestSummaryRes Quest, int MemberCount,
  DateTime ExpiresAt);

public record QuestAsksRes(List<QuestAskRes> Asks);

public record NudgeRes(string Delivery);

public record GoAgainRes(Guid ChallengeId);

public record LinkRes(string Code, string Url, DateTime ExpiresAt);

public record StreakRes(int Current, int Best);

public record GraceRes(int Left, int Total);

public record MeRes(string? Status, bool IsHost, Guid? HabitId, string Timezone, bool Muted, bool? ShareDone,
  decimal? OwnGoal, string? StartsOn, string Today, string TodayStatus, bool Practice, bool Resting, bool CanUseStrava);

public record MemberTodayRes(UserRefRes User, string Status, bool Nudged, bool CanNudge);

public record TodayRes(string Date, int Done, int Taking, List<MemberTodayRes> Members);

public record MemberRes(UserRefRes User, bool IsHost, DateTime JoinedAt);

public record ChallengeRes(
  Guid Id, string Name, string? Cover, string Habit, decimal? GoalAmount, string? GoalUnit, string? Activity,
  string Task, string[] DaysOfWeek, int LengthDays, bool AllowNfc, bool AllowStrava, bool AutoLetIn, string Status,
  string? StartDate, string? EndDate, int? DayNumber, UserRefRes Host, Guid? PreviousId, Guid? NextId,
  StreakRes Streak, GraceRes Grace, MeRes Me, TodayRes? Today, List<MemberRes> Members, List<UserRefRes> Requests,
  bool AllowGrace);

public record ChallengeListRes(List<ChallengeRes> Quests);

public record QuestSummaryRes(Guid Id, string Name, string? Cover, string Task, string Habit, decimal? GoalAmount,
  string? GoalUnit, string? Activity, string[] DaysOfWeek, int LengthDays, string Status, string? StartDate,
  bool AllowNfc, bool AllowStrava, bool AutoLetIn, bool AllowGrace);

public record JoinPreviewRes(QuestSummaryRes Quest, UserRefRes Inviter, List<UserRefRes> Members, int MemberCount,
  string? MyStatus, bool Full, bool CanUseStrava, DateTime ExpiresAt);

// Public: the inviter's username and the quest. Never other members' names.
// Full: no one else can join (20 friends). Always sent, but optional in the schema so adding it breaks no
// client (a missing value means not full).
public record LinkPreviewRes(string InviterUsername, string Name, string? Cover, string Task, string Habit,
  decimal? GoalAmount, string? GoalUnit, string[] DaysOfWeek, int LengthDays, int MemberCount, DateTime ExpiresAt,
  bool? Full);

public record HistoryDateRes(string Date, string Result, int? StreakAfter);

public record HistoryRes(List<HistoryDateRes> Dates);

// Push devices
public record RegisterDeviceReq(string Token, string Platform);
