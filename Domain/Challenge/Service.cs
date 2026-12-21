using System.Text.Json;
using CSharp_Result;
using Domain.Check;
using Domain.Circle;
using Domain.Entitlement;
using Domain.Exceptions;
using Domain.Friend;
using Domain.Notification;
using Microsoft.Extensions.Logging;

namespace Domain.Challenge;

public record MemberDay(FriendUser User, MemberDayStatus Status, bool Nudged, bool CanNudge, NudgeDelivery? NudgeDelivery);

// "waiting" (my check is due), "done" (I'm done, others aren't) or "all_done".
public record TeamDay(DateOnly Date, int Done, int Taking, List<MemberDay> Members, string Message);

public record MyChallenge(ParticipantStatus? Status, Guid? HabitId, string Timezone, int GraceLeft, bool Muted,
  DateOnly Today, MemberDayStatus TodayStatus, DateOnly? OpenCheckDate, DateTime? SlotOpensAtUtc);

public record WaitingDate(DateOnly Date, int WaitingFor);

public record ChallengeView(Challenge Challenge, MyChallenge Me, TeamDay? Day, List<WaitingDate> WaitingDates);

// One date of the team history. Result: waiting, everyone_finished, held or reset. Member status uses
// the MemberDayStatus names, plus grace_used on the viewer's own row only.
public record HistoryMember(FriendUser User, string Status);
public record HistoryDate(DateOnly Date, string Result, int? StreakAfter, bool? MyGraceUsed, List<HistoryMember> Members);

// A challenge as circle lists show it. Today: the team count for my today, when I take part.
// Closing: it ended but my last check is still open. Together and ScheduledDays: for past challenges.
public record PersonalHabits(int Used, int Limit);

public record TeamCount(DateOnly Date, int Done, int Taking);
public record ChallengeSummary(Challenge Challenge, TeamCount? Today, bool Closing, int? Together, int? ScheduledDays);

public interface IChallengeService : ICheckObserver
{
  // The challenges the user can see (one circle, or all their circles), with today's counts.
  Task<Result<List<ChallengeSummary>>> Summaries(string userId, Guid? circleId, DateTime nowUtc);

  Task<Result<Challenge>> Create(string userId, Guid circleId, ChallengeRecord record, List<string> teamUserIds,
    ChallengeHabitChoice habit, DateTime nowUtc);

  // Null unless the user is in its circle or takes part in it.
  Task<Result<Challenge?>> Get(string userId, Guid challengeId);
  Task<Result<Challenge?>> GetAny(Guid challengeId);
  Task<Result<List<Challenge>>> Search(ChallengeSearch search);

  Task<Result<Unit>> InviteMembers(string hostUserId, Guid challengeId, List<string> userIds, bool notify = true);
  Task<Result<JoinOutcome>> JoinThroughCircle(string userId, JoinTarget target, ChallengeHabitChoice habit, DateTime nowUtc);
  Task<Result<JoinOutcome?>> Join(string userId, Guid challengeId, ChallengeHabitChoice habit, DateTime nowUtc);
  Task<Result<Unit?>> Decline(string userId, Guid challengeId);
  Task<Result<Unit?>> Withdraw(string userId, Guid challengeId, DateTime nowUtc);
  Task<Result<Unit?>> Cancel(string userId, Guid challengeId, DateTime nowUtc);
  Task<Result<Unit?>> Mute(string userId, Guid challengeId, bool muted);

  Task<Result<ChallengeSlots>> Slots(string userId);

  // Personal habits next to challenge slots ("Personal habits: 2 of 2").
  Task<Result<PersonalHabits>> PersonalHabits(string userId);
  Task<Result<ChallengeView?>> View(string userId, Guid challengeId, DateTime nowUtc);
  Task<Result<List<HistoryDate>?>> History(string userId, Guid challengeId, DateTime nowUtc);
  Task<Result<NudgeDelivery>> Nudge(string userId, Guid challengeId, string targetUserId, DateTime nowUtc);

  // Closes joining, confirms dates in order (streak, grace days) and releases slots.
  Task<Result<int>> Tick(DateTime nowUtc);
}

public class ChallengeService(
  IChallengeRepository repo,
  ICircleRepository circles,
  IEntitlementService entitlement,
  Habit.IHabitRepository habits,
  ICheckSettlePolicy settlePolicy,
  IInboxService inbox,
  ILogger<ChallengeService> logger
) : IChallengeService
{
  public async Task<Result<Challenge>> Create(string userId, Guid circleId, ChallengeRecord record,
    List<string> teamUserIds, ChallengeHabitChoice habit, DateTime nowUtc)
  {
    var circle = (Circle.Circle?)await circles.Get(circleId);
    if (circle == null || circle.Members.All(m => m.User.UserId != userId))
      return new NotFoundException("Circle not found", typeof(CirclePrincipal), circleId.ToString());
    var isOwner = circle.Principal.OwnerUserId == userId;

    var team = teamUserIds.Where(id => id != userId).Distinct().ToList();
    if (team.Count == 0) return new InvalidRequestException("teamUserIds", "Choose at least 1 other person");
    if (!ChallengeRules.AllowedWeeks.Contains(record.Weeks))
      return new InvalidRequestException("weeks", "Weeks must be 1, 2, 4 or 8");
    if (!record.IsScheduledOn(record.StartDate))
      return new InvalidRequestException("startDate", "The start date must be one of the chosen days");
    var outsiders = team.Where(id => circle.Members.All(m => m.User.UserId != id)).ToList();
    if (outsiders.Count > 0 && !isOwner) return new ChallengeException(ChallengeError.NotCircleOwner);
    if (record.OpenToLink && !isOwner) return new ChallengeException(ChallengeError.NotCircleOwner);

    // 48 hours in every time zone the team lives in (and anywhere, for an open link).
    var zones = (Dictionary<string, string>)await circles.ListTimezones(team);
    var timezones = team.Select(id => zones.GetValueOrDefault(id, habit.Timezone)).Append(habit.Timezone).ToList();
    if (record.OpenToLink) timezones.Add(ChallengeRules.EarliestTimezone);
    if (!ChallengeTiming.StartsInTime(record.StartDate, timezones, nowUtc))
      return new ChallengeException(ChallengeError.StartTooSoon)
      {
        EarliestStartDate = ChallengeTiming.EarliestStart(record.DaysOfWeek, timezones, nowUtc)
      };

    var quota = await entitlement.ChallengeQuota(userId);
    if (quota.IsFailure()) return quota.FailureOrDefault();
    var created = await repo.Create(new CreateChallengeCommand
    {
      CircleId = circleId,
      HostUserId = userId,
      Record = record,
      JoinDeadlineUtc = ChallengeTiming.JoinDeadline(record.StartDate, timezones, nowUtc),
      HostHabit = habit,
      TeamUserIds = team.Except(outsiders).ToList(),
      Slots = quota.Get(),
    });
    if (created.IsFailure()) return await this.SlotsFailure(userId, created.FailureOrDefault());
    var id = created.Get().Id;

    if (outsiders.Count > 0)
    {
      var invites = await circles.CreateInvites(circleId, userId,
        outsiders.Select(o => new CircleInviteRecord { InviteeUserId = o, ChallengeId = id }).ToList(),
        nowUtc + CircleRules.InviteLifetime);
      if (invites.IsFailure()) return invites.FailureOrDefault();
      var added = await repo.AddInvited(id, outsiders);
      if (added.IsFailure()) return added.FailureOrDefault();
      var host = circle.Members.First(m => m.User.UserId == userId).User;
      foreach (var i in invites.Get())
        await CircleService.Notify(logger, inbox, i.Invitee.UserId, new InboxNotificationRecord
        {
          Kind = InboxKinds.CircleInvite,
          Title = $"{host.Username} invited you",
          Body = $"Join {circle.Principal.Record.Name} and {record.Task}",
          ActorUserId = userId,
          Data = JsonSerializer.Serialize(new { inviteId = i.Principal.Id, circleId, challengeId = id }),
          DedupeKey = $"{InboxKinds.CircleInvite}:{i.Principal.Id}",
        });
    }

    var challenge = (Challenge?)await repo.Get(id);
    foreach (var member in team.Except(outsiders)) await NotifyChallengeInvite(challenge!, member);
    return challenge!;
  }

  public async Task<Result<List<ChallengeSummary>>> Summaries(string userId, Guid? circleId, DateTime nowUtc)
  {
    var found = await repo.Search(new ChallengeSearch { UserId = userId, CircleId = circleId });
    if (found.IsFailure()) return found.FailureOrDefault();
    var list = new List<ChallengeSummary>();
    foreach (var c in found.Get())
    {
      var me = c.Participants.FirstOrDefault(p => p.User.UserId == userId && p.HabitId != null &&
        p.Record.Status is ParticipantStatus.Joined or ParticipantStatus.Left or ParticipantStatus.Removed);
      TeamCount? today = null;
      var closing = false;
      if (me != null && c.Principal.Status is ChallengeStatus.Active or ChallengeStatus.Ended)
      {
        var date = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(me.Timezone));
        var checks = await this.Checks(c, date, date);
        closing = c.Principal.Status == ChallengeStatus.Ended &&
                  checks.Any(x => x.HabitId == me.HabitId && x.Status == CheckStatus.Pending);
        if (c.Principal.Record.IsScheduledOn(date) && (c.Principal.Status == ChallengeStatus.Active || closing))
        {
          var taking = Taking(c);
          today = new TeamCount(date,
            taking.Count(p => checks.Any(x => x.HabitId == p.HabitId && x.Status == CheckStatus.Done)), taking.Count);
        }
      }

      int? together = null, scheduled = null;
      if (c.Principal.Status is ChallengeStatus.Ended)
      {
        var days = (List<ChallengeDayPrincipal>)await repo.ListDays(c.Principal.Id);
        together = days.Count(d => d.Result == DayResult.EveryoneFinished);
        var last = c.Principal.EndedOn ?? c.Principal.Record.EndDate;
        scheduled = c.Principal.Record.ScheduledDates().Count(d => d <= last);
      }

      list.Add(new ChallengeSummary(c, today, closing, together, scheduled));
    }

    return list;
  }

  public async Task<Result<Challenge?>> Get(string userId, Guid challengeId)
  {
    var challenge = await repo.Get(challengeId);
    if (challenge.IsFailure() || challenge.Get() is not { } c) return challenge;
    if (c.Participants.Any(p => p.User.UserId == userId)) return c;
    var circle = await circles.Get(c.Principal.CircleId);
    if (circle.IsFailure()) return circle.FailureOrDefault();
    return circle.Get() is { } ci && ci.Members.Any(m => m.User.UserId == userId) ? c : (Challenge?)null;
  }

  public Task<Result<Challenge?>> GetAny(Guid challengeId) => repo.Get(challengeId);

  public Task<Result<List<Challenge>>> Search(ChallengeSearch search) => repo.Search(search);

  public async Task<Result<Unit>> InviteMembers(string hostUserId, Guid challengeId, List<string> userIds,
    bool notify = true)
  {
    if (userIds.Count == 0) return new Unit();
    var added = await repo.AddInvited(challengeId, userIds);
    if (added.IsFailure()) return added.FailureOrDefault();
    if (!notify) return new Unit();
    var challenge = (Challenge?)await repo.Get(challengeId);
    if (challenge != null)
      foreach (var u in added.Get())
        await NotifyChallengeInvite(challenge, u, hostUserId);
    return new Unit();
  }

  public async Task<Result<JoinOutcome>> JoinThroughCircle(string userId, JoinTarget target,
    ChallengeHabitChoice habit, DateTime nowUtc)
  {
    var quota = await entitlement.ChallengeQuota(userId);
    if (quota.IsFailure()) return quota.FailureOrDefault();
    var joined = await circles.Join(new JoinCommand
    {
      UserId = userId,
      CircleId = target.CircleId,
      InviteId = target.InviteId,
      ChallengeId = target.ChallengeId,
      Habit = habit,
      Slots = quota.Get(),
      NowUtc = nowUtc
    });
    return joined.IsFailure() ? await this.SlotsFailure(userId, joined.FailureOrDefault()) : joined;
  }

  public async Task<Result<JoinOutcome?>> Join(string userId, Guid challengeId, ChallengeHabitChoice habit,
    DateTime nowUtc)
  {
    var challenge = (Challenge?)await Get(userId, challengeId);
    if (challenge == null) return (JoinOutcome?)null;
    var quota = await entitlement.ChallengeQuota(userId);
    if (quota.IsFailure()) return quota.FailureOrDefault();
    var joined = await circles.Join(new JoinCommand
    {
      UserId = userId,
      CircleId = challenge.Principal.CircleId,
      ChallengeId = challengeId,
      Habit = habit,
      Slots = quota.Get(),
      RequireMember = true,
      NowUtc = nowUtc
    });
    return joined.IsFailure() ? await this.SlotsFailure(userId, joined.FailureOrDefault()) : joined.Get();
  }

  public async Task<Result<Unit?>> Decline(string userId, Guid challengeId)
  {
    var changed = await repo.SetStatus(challengeId, userId, ParticipantStatus.Invited, ParticipantStatus.Declined);
    if (changed.IsFailure()) return changed.FailureOrDefault();
    return changed.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<Unit?>> Withdraw(string userId, Guid challengeId, DateTime nowUtc)
  {
    var challenge = (Challenge?)await Get(userId, challengeId);
    if (challenge == null) return (Unit?)null;
    if (challenge.Principal.Status != ChallengeStatus.Upcoming || nowUtc >= challenge.Principal.JoinDeadlineUtc)
      return new ChallengeException(ChallengeError.JoinClosed);
    var withdrawn = await repo.Withdraw(challengeId, userId);
    if (withdrawn.IsFailure()) return withdrawn.FailureOrDefault();
    return withdrawn.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<Unit?>> Cancel(string userId, Guid challengeId, DateTime nowUtc)
  {
    var challenge = (Challenge?)await Get(userId, challengeId);
    if (challenge == null) return (Unit?)null;
    if (challenge.Principal.HostUserId != userId)
      return new InvalidRequestException("challengeId", "Only the host can cancel the challenge");
    var host = challenge.Participants.First(p => p.User.UserId == userId);
    var started = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(host.Timezone)) >= challenge.Principal.Record.StartDate;
    if (challenge.Principal.Status is not (ChallengeStatus.Upcoming or ChallengeStatus.Active) || started)
      return new InvalidRequestException("challengeId", "A challenge can only be cancelled before it starts");
    // The host knows; everyone else hears who cancelled (not "We needed 2 people").
    return await CancelAndTell(challenge, nowUtc, $"{host.User.Username} cancelled the challenge", userId)
      ? new Unit()
      : (Unit?)null;
  }

  public async Task<Result<Unit?>> Mute(string userId, Guid challengeId, bool muted)
  {
    var changed = await repo.SetMuted(challengeId, userId, muted);
    if (changed.IsFailure()) return changed.FailureOrDefault();
    return changed.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<ChallengeSlots>> Slots(string userId)
  {
    var quota = await entitlement.ChallengeQuota(userId);
    if (quota.IsFailure()) return quota.FailureOrDefault();
    var held = await repo.ListHeldSlots(userId);
    if (held.IsFailure()) return held.FailureOrDefault();
    var used = held.Get().Where(h => h.HabitId != null).ToList();
    var next = used.Where(h => h.EndsOn != null).Select(h => (DateOnly?)h.EndsOn!.Value.AddDays(1)).Min();
    return new ChallengeSlots(quota.Get().Tier, used.Count, quota.Get().Limit, next);
  }

  public async Task<Result<PersonalHabits>> PersonalHabits(string userId)
  {
    var quota = await entitlement.HabitQuota(userId);
    if (quota.IsFailure()) return quota.FailureOrDefault();
    var used = await habits.CountHabitsForUser(userId);
    if (used.IsFailure()) return used.FailureOrDefault();
    return new PersonalHabits(used.Get(), quota.Get().Limit);
  }

  public async Task<Result<ChallengeView?>> View(string userId, Guid challengeId, DateTime nowUtc)
  {
    var found = await Get(userId, challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } c) return (ChallengeView?)null;
    var me = c.Participants.FirstOrDefault(p => p.User.UserId == userId);
    var zones = (Dictionary<string, string>)await circles.ListTimezones([userId]);
    var myTz = me?.Timezone ?? zones.GetValueOrDefault(userId, "UTC");
    var today = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(myTz));

    var taking = Taking(c);
    var from = c.Principal.Streak.ConfirmedThrough?.AddDays(1) ?? c.Principal.Record.StartDate;
    var to = today.AddDays(1) < c.Principal.Record.EndDate ? today.AddDays(1) : c.Principal.Record.EndDate;
    var checks = await this.Checks(c, from < today ? from : today, to);
    var nudges = (List<ChallengeNudgePrincipal>)await repo.ListNudges(challengeId, today.AddDays(-1), today.AddDays(1));

    TeamDay? day = null;
    if (c.Principal.Status is ChallengeStatus.Active or ChallengeStatus.Ended && c.Principal.Record.IsScheduledOn(today))
    {
      var iTakePart = me?.Record.Status == ParticipantStatus.Joined;
      var members = taking.Select(p =>
      {
        var status = StatusOn(p, today, checks, nowUtc);
        var theirToday = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(p.Timezone));
        var nudged = nudges.Any(n => n.TargetUserId == p.User.UserId && n.Date == today);
        var can = iTakePart && p.User.UserId != userId && status == MemberDayStatus.Open && theirToday == today &&
                  !nudged && !p.Record.Muted;
        return new MemberDay(p.User, status, nudged, can, can ? NudgeDelivery.Inbox : null);
      }).ToList();
      var done = members.Count(m => m.Status == MemberDayStatus.Done);
      var mine = members.FirstOrDefault(m => m.User.UserId == userId)?.Status;
      var message = done == members.Count ? "all_done" : mine == MemberDayStatus.Done ? "done" : "waiting";
      day = new TeamDay(today, done, members.Count, members, message);
    }

    var waiting = new List<WaitingDate>();
    for (var d = from; d < today && d <= c.Principal.Record.EndDate; d = d.AddDays(1))
    {
      if (!c.Principal.Record.IsScheduledOn(d)) continue;
      var open = taking.Count(p => StatusOn(p, d, checks, nowUtc) is MemberDayStatus.Open or MemberDayStatus.Waiting);
      if (open > 0) waiting.Add(new WaitingDate(d, open));
    }

    var myStatus = me is { HabitId: not null } && c.Principal.Record.IsScheduledOn(today)
      ? StatusOn(me, today, checks, nowUtc)
      : MemberDayStatus.NotScheduled;
    var openCheck = me is { HabitId: { } habitId }
      ? checks.Where(x => x.HabitId == habitId && x.Status == CheckStatus.Pending).Select(x => (DateOnly?)x.Date).Min()
      : null;
    var slotOpens = openCheck is { } oc && me?.Record.Status is ParticipantStatus.Left or ParticipantStatus.Removed
      ? CheckWindow.For(oc, CheckWindow.Resolve(myTz)).DeadlineUtc + CheckWindow.Grace
      : (DateTime?)null;
    var myView = new MyChallenge(me?.Record.Status, me?.HabitId, myTz, me is { HasGrace: true } ? 1 : 0,
      me?.Record.Muted ?? false, today, myStatus, openCheck, slotOpens);
    return new ChallengeView(c, myView, day, waiting);
  }

  public async Task<Result<List<HistoryDate>?>> History(string userId, Guid challengeId, DateTime nowUtc)
  {
    var found = await Get(userId, challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } c) return (List<HistoryDate>?)null;
    var me = c.Participants.FirstOrDefault(p => p.User.UserId == userId);
    var days = ((List<ChallengeDayPrincipal>)await repo.ListDays(challengeId)).ToDictionary(d => d.Date);
    var last = c.Principal.EndedOn ?? c.Principal.Record.EndDate;
    var latest = c.Participants.Where(p => p.HabitId != null)
      .Select(p => CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(p.Timezone))).DefaultIfEmpty(DateOnly.MinValue).Max();
    if (latest < last) last = latest;
    var checks = await this.Checks(c, c.Principal.Record.StartDate, last);

    var dates = new List<HistoryDate>();
    foreach (var d in c.Principal.Record.ScheduledDates().Where(d => d <= last).OrderByDescending(d => d))
    {
      var people = c.Participants.Where(p => p.HabitId != null &&
          (p.Record.Status == ParticipantStatus.Joined || checks.Any(x => x.HabitId == p.HabitId && x.Date == d)))
        .Select(p =>
        {
          var status = StatusOn(p, d, checks, nowUtc);
          var name = p.GraceUsedOn == d ? (p.User.UserId == userId ? "grace_used" : "protected") : Name(status);
          return new HistoryMember(p.User, name);
        }).ToList();
      var confirmed = days.GetValueOrDefault(d);
      dates.Add(new HistoryDate(d, confirmed == null ? "waiting" : Name(confirmed.Result), confirmed?.StreakAfter,
        me?.GraceUsedOn == d ? true : null, people));
    }

    return dates;
  }

  public async Task<Result<NudgeDelivery>> Nudge(string userId, Guid challengeId, string targetUserId, DateTime nowUtc)
  {
    var found = await Get(userId, challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } c)
      return new NotFoundException("Challenge not found", typeof(ChallengePrincipal), challengeId.ToString());
    var sender = c.Participants.FirstOrDefault(p => p.User.UserId == userId);
    var target = c.Participants.FirstOrDefault(p => p.User.UserId == targetUserId);
    string? reason = null;
    if (targetUserId == userId) reason = "self";
    else if (sender?.Record.Status != ParticipantStatus.Joined || target?.Record.Status != ParticipantStatus.Joined)
      reason = "not_participant";
    else if (target.Record.Muted) reason = "muted";
    if (reason != null) return new ChallengeException(ChallengeError.NudgeNotAllowed) { Reason = reason };

    // The target's own today: Monday in Los Angeles can still be nudged while Singapore is on Tuesday.
    var date = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(target!.Timezone));
    var status = c.Principal.Status == ChallengeStatus.Active && c.Principal.Record.IsScheduledOn(date)
      ? StatusOn(target, date, await this.Checks(c, date, date), nowUtc)
      : MemberDayStatus.NotScheduled;
    reason = status switch
    {
      MemberDayStatus.Open => null,
      MemberDayStatus.Done => "done",
      MemberDayStatus.Protected => "protected",
      _ => "not_open",
    };
    if (reason != null) return new ChallengeException(ChallengeError.NudgeNotAllowed) { Reason = reason };

    var delivery = NudgeDelivery.Inbox;
    var created = await repo.CreateNudge(new ChallengeNudgePrincipal(challengeId, targetUserId, date, userId, delivery,
      nowUtc));
    if (created.IsFailure()) return created.FailureOrDefault();
    if (!created.Get()) return new ChallengeException(ChallengeError.AlreadyNudged);

    var task = c.Principal.Record.Task;
    await CircleService.Notify(logger, inbox, targetUserId, DayItem(c, date,
      $"{sender!.User.Username} nudged you", ChallengeTexts.Body(task, ChallengeTexts.NudgeQuestion(task)), userId), upsert: true);
    return delivery;
  }

  public async Task OnCheckChanged(string userId, Guid habitId, DateOnly localDate, CheckStatus status,
    DateTime nowUtc)
  {
    // Only finishes (and undoing one) change what teammates see.
    if (status is not (CheckStatus.Done or CheckStatus.Pending)) return;
    var c = (Challenge?)await repo.GetByHabit(habitId);
    if (c == null || c.Principal.Status != ChallengeStatus.Active) return;
    var taking = Taking(c);
    var checks = await this.Checks(c, localDate, localDate);
    var done = taking.Where(p => checks.Any(x => x.HabitId == p.HabitId && x.Status == CheckStatus.Done)).ToList();
    var bump = status == CheckStatus.Done;
    foreach (var r in taking.Where(p => p.User.UserId != userId))
    {
      var finishers = done.Where(p => p.User.UserId != r.User.UserId).Select(p => p.User.Username).ToList();
      if (finishers.Count == 0) continue;
      var rDone = done.Any(p => p.User.UserId == r.User.UserId);
      var title = done.Count == taking.Count ? ChallengeTexts.EveryoneFinished : ChallengeTexts.Finished(finishers);
      var rest = rDone ? ChallengeTexts.YouAreDone
        : StatusOn(r, localDate, checks, nowUtc) == MemberDayStatus.Protected
          ? ChallengeTexts.Progress(done.Count, taking.Count)
          : ChallengeTexts.StillOpen;
      await CircleService.Notify(logger, inbox, r.User.UserId,
        DayItem(c, localDate, title, ChallengeTexts.Body(c.Principal.Record.Task, rest), userId), upsert: true, bump);
    }
  }

  public async Task<Result<int>> Tick(DateTime nowUtc)
  {
    var changed = 0;
    var due = (List<Challenge>)await repo.ListDue(nowUtc);
    foreach (var c in due)
    {
      try
      {
        if (c.Principal.Status == ChallengeStatus.Upcoming) changed += await CloseJoining(c, nowUtc);
        else changed += await ConfirmDates(c, nowUtc);
      }
      catch (Exception e)
      {
        // One challenge's failure must not stop the rest; it is retried on the next tick.
        logger.LogError(e, "Challenge tick failed for ChallengeId={ChallengeId}", c.Principal.Id);
      }
    }

    changed += await ReleaseSlots(nowUtc);
    return changed;
  }

  private async Task<int> CloseJoining(Challenge c, DateTime nowUtc)
  {
    var joined = Taking(c);
    if (joined.Count < ChallengeRules.MinParticipants)
      return await CancelAndTell(c, nowUtc, "We needed 2 people") ? 1 : 0;
    if (!(bool)await repo.Activate(c.Principal.Id)) return 0;
    foreach (var p in joined)
      await CircleService.Notify(logger, inbox, p.User.UserId, new InboxNotificationRecord
      {
        Kind = InboxKinds.ChallengeStarted,
        Title = $"{c.Principal.Record.Task} starts {ChallengeTexts.ShortDate(c.Principal.Record.StartDate)}",
        Body = $"{c.CircleName} · Finish before midnight in your time zone.",
        Data = JsonSerializer.Serialize(new { challengeId = c.Principal.Id }),
        DedupeKey = $"{InboxKinds.ChallengeStarted}:{c.Principal.Id}",
      });
    return 1;
  }

  private async Task<bool> CancelAndTell(Challenge c, DateTime nowUtc, string title, string? skipUserId = null)
  {
    if (!(bool)await repo.Cancel(c.Principal.Id, nowUtc)) return false;
    foreach (var p in c.Participants.Where(p =>
               p.Record.Status is ParticipantStatus.Joined or ParticipantStatus.Invited && p.User.UserId != skipUserId))
      await CircleService.Notify(logger, inbox, p.User.UserId, new InboxNotificationRecord
      {
        Kind = InboxKinds.ChallengeCancelled,
        Title = title,
        Body = ChallengeTexts.Body(c.Principal.Record.Task, "Nothing started. No charges."),
        Data = JsonSerializer.Serialize(new { challengeId = c.Principal.Id }),
        DedupeKey = $"{InboxKinds.ChallengeCancelled}:{c.Principal.Id}",
      });
    return true;
  }

  // Confirms dates in order once every result is final, spending grace days (A1).
  private async Task<int> ConfirmDates(Challenge c, DateTime nowUtc)
  {
    var p = c.Principal;
    var last = p.EndedOn ?? p.Record.EndDate;
    var from = p.Streak.ConfirmedThrough?.AddDays(1) ?? p.Record.StartDate;
    if (from > last) return 0;
    var latest = DateOnly.FromDateTime(nowUtc).AddDays(1);
    var to = latest < last ? latest : last;
    if (from > to) return 0;
    var checks = await this.Checks(c, from, to);

    var members = c.Participants.Where(x => x.HabitId != null &&
      x.Record.Status is ParticipantStatus.Joined or ParticipantStatus.Left or ParticipantStatus.Removed).ToList();
    var dates = new List<(DateOnly, List<MemberOutcome>)>();
    for (var d = from; d <= to; d = d.AddDays(1))
    {
      if (!p.Record.IsScheduledOn(d)) continue;
      var outcomes = new List<MemberOutcome>();
      foreach (var m in members)
      {
        var departed = m.Record.Status != ParticipantStatus.Joined;
        var check = checks.FirstOrDefault(x => x.HabitId == m.HabitId && x.Date == d);
        if (departed && check == null) continue; // left before this date
        outcomes.Add(Outcome(m, d, check, departed, nowUtc));
      }

      dates.Add((d, outcomes));
    }

    var grace = members.Where(m => m.HasGrace).Select(m => m.User.UserId).ToHashSet();
    var verdicts = TeamStreak.ConfirmInOrder(p.Streak, dates, grace);
    if (verdicts.Count == 0) return 0;

    var through = verdicts[^1].Date;
    var lastScheduled = p.Record.ScheduledDates().Where(d => d <= last).DefaultIfEmpty(last).Max();
    var status = through >= lastScheduled ? ChallengeStatus.Ended : p.Status;
    var saved = await repo.Confirm(new ConfirmDays(p.Id,
      new ChallengeStreak(verdicts[^1].StreakAfter, verdicts[^1].BestAfter, through), verdicts, status), nowUtc);
    if (!(bool)saved) return 0;

    var taking = Taking(c);
    foreach (var v in verdicts)
    {
      var (title, rest) = v.Result switch
      {
        DayResult.EveryoneFinished => ("Streak +1", ChallengeTexts.StreakConfirmed(
          dates.First(x => x.Item1 == v.Date).Item2.Count(o => o.Status == MemberDayStatus.Done), v.Date)),
        DayResult.Held => ("Streak held", ChallengeTexts.StreakHeld(v.StreakAfter)),
        _ => ("Streak reset", ChallengeTexts.StreakReset(
          p.Record.ScheduledDates().FirstOrDefault(d => d > v.Date) is var n && n != default ? n : null, v.BestAfter)),
      };
      foreach (var m in taking)
        await CircleService.Notify(logger, inbox, m.User.UserId,
          DayItem(c, v.Date, title, ChallengeTexts.Body(p.Record.Task, rest), null), upsert: true);
      foreach (var u in v.GraceUsedBy)
        await CircleService.Notify(logger, inbox, u, new InboxNotificationRecord
        {
          Kind = InboxKinds.ChallengeGraceUsed,
          Title = "You’ve used your grace day",
          Body = ChallengeTexts.Body(p.Record.Task, "You’ve used your grace day for this challenge."),
          Data = JsonSerializer.Serialize(new { challengeId = p.Id, date = v.Date.ToString("yyyy-MM-dd") }),
          DedupeKey = $"{InboxKinds.ChallengeGraceUsed}:{p.Id}",
        });
    }

    if (status == ChallengeStatus.Ended)
    {
      var all = (List<ChallengeDayPrincipal>)await repo.ListDays(p.Id);
      var together = all.Count(d => d.Result == DayResult.EveryoneFinished);
      foreach (var m in members)
        await CircleService.Notify(logger, inbox, m.User.UserId, new InboxNotificationRecord
        {
          Kind = InboxKinds.ChallengeResults,
          Title = "Your results are ready",
          Body = ChallengeTexts.Body(p.Record.Task, $"{together} of {all.Count} days"),
          Data = JsonSerializer.Serialize(new { challengeId = p.Id }),
          DedupeKey = $"{InboxKinds.ChallengeResults}:{p.Id}",
        });
    }

    return verdicts.Count;
  }

  // A slot frees once the member's last check is final, including any wait for late proof.
  private async Task<int> ReleaseSlots(DateTime nowUtc)
  {
    var held = (List<HeldSlot>)await repo.ListHeldSlots(null);
    var free = held.Where(h =>
        h.ChallengeStatus == ChallengeStatus.Cancelled || h.HabitId == null ||
        h.Status is ParticipantStatus.Withdrawn or ParticipantStatus.Declined ||
        (!h.HasPendingCheck && h.EndsOn is { } end &&
         nowUtc >= CheckWindow.For(end, CheckWindow.Resolve(h.Timezone)).DeadlineUtc + settlePolicy.WaitFor(h.ProofKey)))
      .Select(h => (h.ChallengeId, h.UserId)).ToList();
    return free.Count == 0 ? 0 : (int)await repo.ReleaseSlots(free, nowUtc);
  }

  private MemberOutcome Outcome(ChallengeParticipantPrincipal m, DateOnly d, ChallengeCheck? check, bool departed,
    DateTime nowUtc)
  {
    var tz = CheckWindow.Resolve(m.Timezone);
    if (check == null)
    {
      // No check was ever opened (e.g. the scheduler never ran for it): the day counts as missed
      // once it has settled.
      var (_, deadline) = CheckWindow.For(d, tz);
      var settled = nowUtc >= deadline + settlePolicy.WaitFor(null) + TimeSpan.FromHours(1);
      return new MemberOutcome(m.User.UserId, settled ? MemberDayStatus.Missed : MemberDayStatus.Open, settled, departed);
    }

    var final = check.Status != CheckStatus.Pending && nowUtc >= check.DeadlineUtc + settlePolicy.WaitFor(check.ProofKey);
    return new MemberOutcome(m.User.UserId, ToMemberStatus(check.Status), final, departed);
  }

  private static MemberDayStatus StatusOn(ChallengeParticipantPrincipal p, DateOnly date, List<ChallengeCheck> checks,
    DateTime nowUtc)
  {
    var check = checks.FirstOrDefault(x => x.HabitId == p.HabitId && x.Date == date);
    if (check != null)
      return check.Status == CheckStatus.Pending && nowUtc < check.OpensAtUtc
        ? MemberDayStatus.Waiting
        : ToMemberStatus(check.Status);
    var (opens, deadline) = CheckWindow.For(date, CheckWindow.Resolve(p.Timezone));
    return nowUtc < opens ? MemberDayStatus.Waiting : nowUtc < deadline ? MemberDayStatus.Open : MemberDayStatus.Missed;
  }

  private static MemberDayStatus ToMemberStatus(CheckStatus s) => s switch
  {
    CheckStatus.Pending => MemberDayStatus.Open,
    CheckStatus.Done => MemberDayStatus.Done,
    CheckStatus.Missed => MemberDayStatus.Missed,
    _ => MemberDayStatus.Protected,
  };

  public static string Name(MemberDayStatus s) => s switch
  {
    MemberDayStatus.NotScheduled => "not_scheduled",
    _ => s.ToString().ToLowerInvariant(),
  };

  public static string Name(DayResult r) => r switch
  {
    DayResult.EveryoneFinished => "everyone_finished",
    DayResult.Held => "held",
    _ => "reset",
  };

  // Members taking part now, in a stable order: host first, then by join time.
  private static List<ChallengeParticipantPrincipal> Taking(Challenge c) =>
  [
    .. c.Participants.Where(p => p.Record.Status == ParticipantStatus.Joined && p.HabitId != null)
      .OrderBy(p => p.User.UserId == c.Principal.HostUserId ? 0 : 1).ThenBy(p => p.JoinedAtUtc),
  ];

  private async Task<List<ChallengeCheck>> Checks(Challenge c, DateOnly from, DateOnly to)
  {
    var habits = c.Participants.Where(p => p.HabitId != null).Select(p => p.HabitId!.Value).ToList();
    if (habits.Count == 0) return [];
    return (List<ChallengeCheck>)await repo.ListChecks(habits, from, to);
  }

  // One inbox item per challenge and date for each member.
  private static InboxNotificationRecord DayItem(Challenge c, DateOnly date, string title, string body,
    string? actorUserId) => new()
    {
      Kind = InboxKinds.ChallengeDay,
      Title = title,
      Body = body,
      ActorUserId = actorUserId,
      Data = JsonSerializer.Serialize(new { challengeId = c.Principal.Id, date = date.ToString("yyyy-MM-dd") }),
      DedupeKey = $"{InboxKinds.ChallengeDay}:{c.Principal.Id}:{date:yyyy-MM-dd}",
    };

  private async Task NotifyChallengeInvite(Challenge c, string userId, string? hostUserId = null)
  {
    var host = hostUserId == null || hostUserId == c.Host.UserId
      ? c.Host
      : c.Participants.FirstOrDefault(p => p.User.UserId == hostUserId)?.User ?? c.Host;
    await CircleService.Notify(logger, inbox, userId, new InboxNotificationRecord
    {
      Kind = InboxKinds.ChallengeInvite,
      Title = $"{host.Username} invited you",
      Body = $"Join {c.Principal.Record.Task}",
      ActorUserId = host.UserId,
      Data = JsonSerializer.Serialize(new { challengeId = c.Principal.Id, circleId = c.Principal.CircleId }),
      DedupeKey = $"{InboxKinds.ChallengeInvite}:{c.Principal.Id}",
    });
  }

  // SlotsFull from the repository carries no counts: add the user's slots for the response.
  private async Task<Exception> SlotsFailure(string userId, Exception e)
  {
    if (e is not ChallengeException { Error: ChallengeError.SlotsFull }) return e;
    var slots = await Slots(userId);
    return new ChallengeException(ChallengeError.SlotsFull) { Slots = slots.IsSuccess() ? slots.Get() : null };
  }
}
