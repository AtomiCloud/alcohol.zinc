using System.Globalization;
using App.Utility;
using Domain.Challenge;
using Domain.Circle;
using Domain.Friend;

namespace App.Modules.Challenge.API.V1;

public static class ChallengeApiMapper
{
  // The app opens this link; argon serves lazytax.club/c/{code} for people without the app.
  public const string LinkBase = "https://t.lazytax.club/c/";

  private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
  private static DateTime Utc(DateTime t) => DateTime.SpecifyKind(t, DateTimeKind.Utc);
  private static string Snake(string s) => string.Concat(s.Select((c, i) =>
    char.IsUpper(c) ? (i > 0 ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));

  public static UserRefRes ToRes(this FriendUser u) => new(u.UserId, u.Username);

  public static ChallengeHabitChoice ToDomain(this ChallengeHabitReq req) => new()
  {
    Timezone = req.Timezone,
    HabitTime = req.HabitTime?.ToTime(),
    NotificationTime = req.NotificationTime?.ToTime(),
    Stake = decimal.Parse(req.Stake, CultureInfo.InvariantCulture),
    CharityId = req.CharityId == Guid.Empty ? null : req.CharityId,
  };

  public static ChallengeRecord ToRecord(this CreateChallengeReq req) => new()
  {
    Task = req.Task.Trim(),
    DaysOfWeek = req.DaysOfWeek.Select(Habit.API.V1.HabitReqRules.CanonicalDay).Distinct().ToArray(),
    StartDate = DateOnly.ParseExact(req.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture),
    Weeks = req.Weeks,
    OpenToLink = req.OpenToLink,
  };

  public static string ToRes(this ChallengeStatus s) => s.ToString().ToLowerInvariant();
  public static string ToRes(this ParticipantStatus s) => s.ToString().ToLowerInvariant();
  public static string ToRes(this NudgeDelivery d) => d.ToString().ToLowerInvariant();
  public static string ToRes(this MemberDayStatus s) => Snake(s.ToString());

  public static CircleInviteRes ToRes(this CircleInvite i) =>
    new(i.Principal.Id, i.Principal.CircleId, i.CircleName, i.Inviter.ToRes(), i.Invitee.ToRes(),
      i.Principal.Record.ChallengeId, Utc(i.Principal.ExpiresAtUtc));

  public static PendingInviteRes ToPendingRes(this CircleInvite i) =>
    new(i.Principal.Id, i.Invitee.ToRes(), i.Principal.Record.ChallengeId, Utc(i.Principal.ExpiresAtUtc));

  public static CircleCardRes ToCardRes(this Circle c, string userId, IEnumerable<ChallengeSummary> challenges) =>
    new(c.Principal.Id, c.Principal.Record.Name, c.Owner.ToRes(), c.Members.Count, c.Principal.OwnerUserId == userId,
      challenges.Where(s => s.Challenge.Principal.CircleId == c.Principal.Id &&
                            (s.Challenge.Principal.Status is ChallengeStatus.Upcoming or ChallengeStatus.Active ||
                             s.Closing))
        .Select(s => new CircleChallengeRes(s.Challenge.Principal.Id, s.Challenge.Principal.Record.Task,
          s.Challenge.Principal.Status.ToRes(),
          s.Today is { } t ? new TeamTodayRes(D(t.Date), t.Done, t.Taking) : null))
        .ToList());

  public static ChallengeSummaryRes ToSummaryRes(this ChallengeSummary s, string userId)
  {
    var p = s.Challenge.Principal;
    return new ChallengeSummaryRes(p.Id, p.Record.Task, p.Status.ToRes(), D(p.Record.StartDate), D(p.Record.EndDate),
      s.Challenge.Participants.Count(x => x.Record.Status == ParticipantStatus.Joined),
      s.Challenge.Participants.Any(x => x.User.UserId == userId && x.Record.Status == ParticipantStatus.Joined),
      s.Together, s.ScheduledDays);
  }

  public static CircleRes ToRes(this Circle c, string userId, List<CircleInvite> pending,
    List<ChallengeSummary> challenges)
  {
    var mine = challenges.Where(s => s.Challenge.Principal.CircleId == c.Principal.Id).ToList();
    List<ChallengeSummaryRes> Of(params ChallengeStatus[] st) =>
      mine.Where(s => st.Contains(s.Challenge.Principal.Status)).Select(s => s.ToSummaryRes(userId)).ToList();
    return new CircleRes(c.Principal.Id, c.Principal.Record.Name, c.Owner.ToRes(), c.Principal.OwnerUserId == userId,
      c.Members.Select(m => new CircleMemberRes(m.User.ToRes(),
        m.User.UserId == c.Principal.OwnerUserId ? "owner" : "member", Utc(m.JoinedAtUtc))).ToList(),
      pending.Select(i => i.ToPendingRes()).ToList(),
      new CircleChallengesRes(Of(ChallengeStatus.Upcoming), Of(ChallengeStatus.Active),
        Of(ChallengeStatus.Ended, ChallengeStatus.Cancelled)));
  }

  public static CircleLinkRes ToRes(this CircleLinkPrincipal l) =>
    new(l.Code, LinkBase + l.Code, l.Record.ChallengeId, Utc(l.ExpiresAtUtc));

  public static SlotsRes ToRes(this ChallengeSlots s) =>
    new(s.Tier, s.Used, s.Limit, s.NextOpensOn is { } d ? D(d) : null);

  public static JoinChallengeRes ToJoinRes(this Domain.Challenge.Challenge c, string userId)
  {
    var p = c.Principal;
    var joined = c.Participants.Where(x => x.Record.Status == ParticipantStatus.Joined).ToList();
    return new JoinChallengeRes(p.Id, p.Record.Task, p.Record.DaysOfWeek, D(p.Record.StartDate), D(p.Record.EndDate),
      p.Record.Weeks, p.Record.ScheduledDates().Count(), Utc(p.JoinDeadlineUtc), joined.Select(x => x.User.ToRes()).ToList(),
      joined.Any(x => x.User.UserId == userId));
  }

  public static JoinPreviewRes ToRes(this JoinPreview p, string userId) =>
    new(p.Target.InviteId, p.Target.Code,
      new JoinCircleRes(p.Circle.Principal.Id, p.Circle.Principal.Record.Name, p.Circle.Owner.ToRes(),
        p.Circle.Members.Select(m => m.User.ToRes()).ToList(), p.Circle.Members.Count),
      p.Inviter.ToRes(), p.IsMember, p.Challenge?.ToJoinRes(userId), p.Slots.ToRes());

  public static JoinRes ToRes(this JoinOutcome o) => new(o.CircleId, o.ChallengeId, o.HabitId);

  public static ChallengeRes ToRes(this ChallengeView v)
  {
    var c = v.Challenge;
    var p = c.Principal;
    var me = v.Me;
    return new ChallengeRes(p.Id, p.CircleId, c.CircleName, c.Host.ToRes(), p.Record.Task, p.Record.DaysOfWeek,
      D(p.Record.StartDate), D(p.Record.EndDate), p.Record.Weeks, p.Record.ScheduledDates().Count(),
      Utc(p.JoinDeadlineUtc), p.Record.OpenToLink, p.Status.ToRes(),
      new StreakRes(p.Streak.Current, p.Streak.Best, p.Streak.ConfirmedThrough is { } t ? D(t) : null),
      new MeRes(me.Status?.ToRes() ?? "none", me.HabitId, me.Timezone, me.GraceLeft, me.Muted, D(me.Today),
        me.TodayStatus.ToRes(), me.OpenCheckDate is { } o ? D(o) : null, me.SlotOpensAtUtc),
      v.Day is { } day
        ? new TeamDayRes(D(day.Date), day.Done, day.Taking,
          day.Members.Select(m => new MemberDayRes(m.User.ToRes(), m.Status.ToRes(), m.Nudged, m.CanNudge,
            m.NudgeDelivery?.ToRes())).ToList(), day.Message)
        : null,
      v.WaitingDates.Select(w => new WaitingDateRes(D(w.Date), w.WaitingFor)).ToList(),
      c.Participants.Where(x => x.Record.Status is ParticipantStatus.Joined or ParticipantStatus.Invited)
        .Select(x => new ParticipantRes(x.User.ToRes(), x.Record.Status.ToRes())).ToList());
  }

  public static HistoryRes ToRes(this List<HistoryDate> dates) =>
    new(dates.Select(d => new HistoryDateRes(D(d.Date), d.Result, d.StreakAfter, d.MyGraceUsed,
      d.Members.Select(m => new HistoryMemberRes(m.User.ToRes(), m.Status)).ToList())).ToList());
}
