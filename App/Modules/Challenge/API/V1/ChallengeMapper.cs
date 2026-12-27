using System.Globalization;
using Domain.Challenge;
using Domain.Friend;

namespace App.Modules.Challenge.API.V1;

public static class ChallengeApiMapper
{
  // The app opens this link; argon serves t.lazytax.club/c/{code} for people without the app.
  public const string LinkBase = "https://t.lazytax.club/c/";

  private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
  private static string? D(DateOnly? d) => d is { } x ? D(x) : null;

  public static UserRefRes ToRes(this FriendUser u) => new(u.UserId, u.Username);

  public static ChallengeRecord ToRecord(this CreateChallengeReq req) => new()
  {
    Name = req.Name ?? "",
    Cover = req.Cover,
    Habit = req.Habit ?? "",
    GoalAmount = req.GoalAmount,
    GoalUnit = req.GoalUnit,
    Activity = req.Activity,
    DaysOfWeek = req.DaysOfWeek ?? [],
    LengthDays = req.LengthDays,
    AllowNfc = req.AllowNfc,
    AllowStrava = req.AllowStrava,
    AutoLetIn = req.AutoLetIn,
    AllowGrace = req.AllowGrace ?? true,
  };

  public static ChallengeRecord ToRecord(this UpdateChallengeReq req) => new()
  {
    Name = req.Name ?? "",
    Cover = req.Cover,
    Habit = req.Habit ?? "",
    GoalAmount = req.GoalAmount,
    GoalUnit = req.GoalUnit,
    Activity = req.Activity,
    DaysOfWeek = req.DaysOfWeek ?? [],
    LengthDays = req.LengthDays,
    AllowNfc = req.AllowNfc,
    AllowStrava = req.AllowStrava,
    AutoLetIn = req.AutoLetIn,
    AllowGrace = req.AllowGrace ?? true,
  };

  public static string ToRes(this ChallengeStatus s) => s.ToString().ToLowerInvariant();
  public static string ToRes(this ParticipantStatus s) => s.ToString().ToLowerInvariant();
  public static string ToRes(this NudgeDelivery d) => d.ToString().ToLowerInvariant();

  public static ChallengeRes ToRes(this QuestView v)
  {
    var c = v.Challenge;
    var p = c.Principal;
    var r = p.Record;
    var me = v.Me;
    return new ChallengeRes(
      p.Id, r.Name, r.Cover, r.Habit, r.GoalAmount, r.GoalUnit, r.Activity, r.Task, r.DaysOfWeek, r.LengthDays,
      r.AllowNfc, r.AllowStrava, r.AutoLetIn, p.Status.ToRes(), D(p.StartDate), D(p.EndDate), v.DayNumber,
      c.Host.ToRes(), p.PreviousId, p.NextId,
      new StreakRes(p.Streak.Current, p.Streak.Best),
      new GraceRes(v.Grace.Left, v.Grace.Total),
      new MeRes(me.Status?.ToRes(), me.IsHost, me.HabitId, me.Timezone, me.Record.Muted, me.Record.ShareDone,
        me.Record.OwnGoal, D(me.StartsOn), D(me.Today), me.TodayStatus, me.Practice, me.Resting, me.CanUseStrava),
      v.Today is { } t
        ? new TodayRes(D(t.Date), t.Done, t.Taking,
          t.Members.Select(m => new MemberTodayRes(m.User.ToRes(), m.Status, m.Nudged, m.CanNudge)).ToList())
        : null,
      c.Members().Select(m => new MemberRes(m.User.ToRes(), m.User.UserId == p.HostUserId, m.JoinedAtUtc)).ToList(),
      v.Requests.Select(u => u.ToRes()).ToList(), r.AllowGrace);
  }

  public static QuestSummaryRes ToSummaryRes(this ChallengePrincipal p) => new(p.Id, p.Record.Name, p.Record.Cover,
    p.Record.Task, p.Record.Habit, p.Record.GoalAmount, p.Record.GoalUnit, p.Record.Activity, p.Record.DaysOfWeek,
    p.Record.LengthDays, p.Status.ToRes(), D(p.StartDate), p.Record.AllowNfc, p.Record.AllowStrava,
    p.Record.AutoLetIn, p.Record.AllowGrace);

  public static JoinPreviewRes ToRes(this JoinPreview p)
  {
    var members = p.Challenge.Members();
    return new JoinPreviewRes(p.Challenge.Principal.ToSummaryRes(), p.Inviter.ToRes(),
      members.Select(m => m.User.ToRes()).ToList(), members.Count, p.MyStatus?.ToRes(), p.Full, p.CanUseStrava,
      p.ExpiresAtUtc);
  }

  public static LinkPreviewRes ToRes(this LinkPreview p) => new(p.InviterUsername, p.Record.Name, p.Record.Cover,
    p.Record.Task, p.Record.Habit, p.Record.GoalAmount, p.Record.GoalUnit, p.Record.DaysOfWeek, p.Record.LengthDays,
    p.MemberCount, p.ExpiresAtUtc);

  public static QuestAskRes ToRes(this QuestAsk a) => new(a.Ask.Id, a.Ask.Record.Code, a.From.ToRes(),
    a.Challenge.Principal.ToSummaryRes(), a.Challenge.Members().Count, a.Ask.Record.ExpiresAtUtc);

  public static LinkRes ToRes(this ChallengeLinkPrincipal l) => new(l.Code, LinkBase + l.Code, l.ExpiresAtUtc);

  public static JoinRes ToRes(this JoinOutcome o) => new(o.ChallengeId, o.Status.ToRes(), o.HabitId);

  public static HistoryRes ToRes(this List<HistoryDate> dates) =>
    new(dates.Select(d => new HistoryDateRes(D(d.Date), d.Result, d.StreakAfter)).ToList());
}
