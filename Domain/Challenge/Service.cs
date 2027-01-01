using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CSharp_Result;
using Domain.Check;
using Domain.Device;
using Domain.Entitlement;
using Domain.Exceptions;
using Domain.Friend;
using Domain.Notification;
using Domain.Proof;
using Domain.Strava;
using Microsoft.Extensions.Logging;

namespace Domain.Challenge;

// How a friend looks today: done, not_yet or resting. Never why they are not done.
public record MemberToday(FriendUser User, string Status, bool Nudged, bool CanNudge);

public record QuestToday(DateOnly Date, int Done, int Taking, List<MemberToday> Members);

// TodayStatus: open, done, protected, missed, waiting or not_scheduled (my own check only).
public record MyQuest(ParticipantStatus? Status, Guid? HabitId, string Timezone, ChallengeParticipantRecord Record,
  DateOnly Today, DateOnly? StartsOn, string TodayStatus, bool Practice, bool Resting, bool CanUseStrava, bool IsHost);

// The group's grace days this week: 1 per friend, new on Monday.
public record GraceWeek(int Left, int Total);

public record QuestView(Challenge Challenge, MyQuest Me, int? DayNumber, QuestToday? Today, GraceWeek Grace,
  List<FriendUser> Requests);

// What the join screen shows for a link.
public record JoinPreview(Challenge Challenge, FriendUser Inviter, ParticipantStatus? MyStatus, bool Full,
  bool CanUseStrava, DateTime ExpiresAtUtc);

// What the public web page may show: the inviter, the quest and how many are in. Never other names.
public record LinkPreview(string InviterUsername, ChallengeRecord Record, int MemberCount, bool Full,
  DateTime ExpiresAtUtc);

// One quest date for the calendar. Result: everyone_finished, covered, held, reset or waiting.
public record HistoryDate(DateOnly Date, string Result, int? StreakAfter);

public interface IChallengeService : ICheckObserver
{
  Task<Result<Challenge>> Create(string userId, ChallengeRecord record, string timezone, bool? shareDone,
    DateTime nowUtc);

  // The user's quests (and the ones they asked to join), each as the quest page shows it.
  Task<Result<List<QuestView>>> List(string userId, DateTime nowUtc);

  // Null unless the user is in the quest or asked to join it.
  Task<Result<QuestView?>> View(string userId, Guid challengeId, DateTime nowUtc);
  Task<Result<List<HistoryDate>?>> History(string userId, Guid challengeId, DateTime nowUtc);

  // Host only. Name, cover and Auto let people in change any time; the rest only before the start.
  Task<Result<Challenge?>> Update(string userId, Guid challengeId, ChallengeRecord record);

  // My own settings for the quest: mute, own goal, Strava consent.
  Task<Result<Unit?>> UpdateMe(string userId, Guid challengeId, bool? muted, decimal? ownGoal, bool clearOwnGoal,
    bool? shareDone);

  // Any member's own share link (made on first ask, for 7 days).
  Task<Result<ChallengeLinkPrincipal?>> Link(string userId, Guid challengeId, DateTime nowUtc);

  // For the public web page: null for an unknown code; InviteExpired only when it has expired.
  Task<Result<LinkPreview?>> PreviewLink(string code, DateTime nowUtc);
  Task<Result<JoinPreview>> Preview(string userId, string code, DateTime nowUtc);
  Task<Result<JoinOutcome>> Join(string userId, string code, string timezone, bool? shareDone, DateTime nowUtc);

  Task<Result<Unit?>> LetIn(string userId, Guid challengeId, string askerUserId, DateTime nowUtc);
  Task<Result<Unit?>> NotNow(string userId, Guid challengeId, string askerUserId);

  // Asking friends straight from the invite sheet. Null: not a member of a live quest. Returns how
  // many were newly asked.
  Task<Result<int?>> AskFriends(string userId, Guid challengeId, List<string> friendUserIds, DateTime nowUtc);

  // The quests friends asked me to join, still open to me, newest first.
  Task<Result<List<QuestAsk>>> ListAsks(string userId, DateTime nowUtc);
  Task<Result<Unit?>> NotNowAsk(string userId, Guid askId);
  Task<Result<Unit?>> Leave(string userId, Guid challengeId, DateTime nowUtc);
  Task<Result<Unit?>> Cancel(string userId, Guid challengeId);
  Task<Result<Guid?>> GoAgain(string userId, Guid challengeId, DateTime nowUtc);

  Task<Result<NudgeDelivery>> Nudge(string userId, Guid challengeId, string targetUserId, DateTime nowUtc);

  // Confirms dates in order (streak, grace days), queues the timed pushes and sends due pushes.
  Task<Result<int>> Tick(DateTime nowUtc);
}

public class ChallengeService(
  IChallengeRepository repo,
  IFriendRepository users,
  IEntitlementService entitlement,
  IProofService proofs,
  ICheckSettlePolicy settlePolicy,
  IInboxService inbox,
  IDeviceService devices,
  ILogger<ChallengeService> logger
) : IChallengeService
{
  public const int LinkCodeLength = 10;
  public const string StravaFeature = "proof.strava";

  // Friends finishing within this wait share one push.
  public static readonly TimeSpan FinishedWait = TimeSpan.FromMinutes(2);
  public static readonly TimeSpan SendAgainAfter = TimeSpan.FromDays(2);
  public static readonly TimeSpan PushTtl = TimeSpan.FromHours(12);
  private const int PushBatch = 20; // pushes claimed at once (one lease)
  private const int PushBatches = 10; // at most 200 a tick

  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

  public async Task<Result<Challenge>> Create(string userId, ChallengeRecord record, string timezone,
    bool? shareDone, DateTime nowUtc)
  {
    // No name: the quest is called after its task (ChallengeRules.DefaultName).
    if (string.IsNullOrWhiteSpace(record.Name))
      record = record with { Name = ChallengeRules.DefaultName(record with { Habit = record.Habit.Trim() }) };
    var invalid = Validate(record with
    {
      Name = record.Name.Trim(), Habit = record.Habit.Trim(), GoalUnit = CleanUnit(record.GoalUnit),
    }, timezone);
    if (invalid != null) return invalid;
    var created = await repo.Create(userId, Clean(record), timezone, nowUtc);
    if (created.IsFailure()) return created.FailureOrDefault();
    var id = created.Get().Id;
    if (shareDone != null && record.AllowStrava)
    {
      // The host's consent; their habit (and its Strava tick) comes when the quest starts.
      var saved = await repo.UpdateMember(id, userId, new ChallengeParticipantRecord { ShareDone = shareDone });
      if (saved.IsFailure()) return saved.FailureOrDefault();
    }

    return (await repo.Get(id)).Then(c => c!, Errors.MapNone);
  }

  public async Task<Result<List<QuestView>>> List(string userId, DateTime nowUtc)
  {
    var found = await repo.Search(new ChallengeSearch { UserId = userId });
    if (found.IsFailure()) return found.FailureOrDefault();
    var views = new List<QuestView>();
    foreach (var c in found.Get()) views.Add(await ToView(userId, c, nowUtc));
    return views;
  }

  public async Task<Result<QuestView?>> View(string userId, Guid challengeId, DateTime nowUtc)
  {
    var c = await Visible(userId, challengeId);
    if (c.IsFailure()) return c.FailureOrDefault();
    return c.Get() is { } found ? await ToView(userId, found, nowUtc) : (QuestView?)null;
  }

  public async Task<Result<List<HistoryDate>?>> History(string userId, Guid challengeId, DateTime nowUtc)
  {
    var found = await Visible(userId, challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } c) return (List<HistoryDate>?)null;
    var me = c.Participants.First(p => p.User.UserId == userId);
    var today = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(me.Timezone));
    var days = ((List<ChallengeDayPrincipal>)await repo.ListDays(challengeId)).ToDictionary(d => d.Date);
    return c.Principal.ScheduledDates().Where(d => d <= today).Select(d =>
    {
      var day = days.GetValueOrDefault(d);
      return new HistoryDate(d, day == null ? "waiting" : Name(day.Result), day?.StreakAfter);
    }).ToList();
  }

  public async Task<Result<Challenge?>> Update(string userId, Guid challengeId, ChallengeRecord record)
  {
    var found = await repo.Get(challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } c || c.Participants.All(p => p.User.UserId != userId || p.Status != ParticipantStatus.Joined))
      return (Challenge?)null;
    if (c.Principal.HostUserId != userId) return new ChallengeException(ChallengeError.NotHost);
    var next = Clean(record);
    var host = c.Participants.First(p => p.User.UserId == userId);
    var invalid = Validate(next, host.Timezone);
    if (invalid != null) return invalid;
    var current = c.Principal.Record;
    var locked = current with { Name = next.Name, Cover = next.Cover, AutoLetIn = next.AutoLetIn };
    if (c.Principal.Status != ChallengeStatus.Waiting && !SameLocked(locked, next))
      return new ChallengeException(ChallengeError.Locked);
    var saved = await repo.UpdateRecord(challengeId, next);
    if (saved.IsFailure()) return saved.FailureOrDefault();
    return await repo.Get(challengeId);
  }

  public async Task<Result<Unit?>> UpdateMe(string userId, Guid challengeId, bool? muted, decimal? ownGoal,
    bool clearOwnGoal, bool? shareDone)
  {
    var found = await repo.Get(challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    var c = found.Get();
    var me = c?.Participants.FirstOrDefault(p => p.User.UserId == userId && p.Status == ParticipantStatus.Joined);
    if (c == null || me == null) return (Unit?)null;

    var record = me.Record;
    if (muted is { } m) record = record with { Muted = m };
    if (clearOwnGoal) record = record with { OwnGoal = null };
    else if (ownGoal is { } goal)
    {
      if (c.Principal.Record.GoalAmount is not { } questGoal || goal < questGoal || goal > ChallengeRules.MaxOwnGoal)
        return new InvalidRequestException("ownGoal", "Your own goal must be at least the quest goal");
      record = record with { OwnGoal = goal };
    }

    if (shareDone is { } share)
    {
      if (share && !c.Principal.Record.AllowStrava)
        return new ChallengeException(ChallengeError.StravaNotAllowed) { Reason = "quest" };
      if (share && !(bool)await entitlement.Allows(userId, StravaFeature))
        return new ChallengeException(ChallengeError.StravaNotAllowed) { Reason = "plan" };
      if (me.HabitId is { } habitId)
      {
        var applied = await ApplyStrava(userId, c.Principal.Record, habitId, share);
        if (applied.IsFailure()) return applied.FailureOrDefault();
      }

      record = record with { ShareDone = share };
    }

    var updated = await repo.UpdateMember(challengeId, userId, record);
    if (updated.IsFailure()) return updated.FailureOrDefault();
    return updated.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<ChallengeLinkPrincipal?>> Link(string userId, Guid challengeId, DateTime nowUtc)
  {
    var found = await repo.Get(challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } c ||
        c.Participants.All(p => p.User.UserId != userId || p.Status != ParticipantStatus.Joined))
      return (ChallengeLinkPrincipal?)null;
    if (c.Principal.Status is ChallengeStatus.Ended or ChallengeStatus.Cancelled)
      return new ChallengeException(ChallengeError.JoinClosed);
    var live = await repo.GetLiveLink(challengeId, userId, nowUtc);
    if (live.IsFailure()) return live.FailureOrDefault();
    if (live.Get() is { } link) return link;
    var made = await repo.CreateLink(new ChallengeLinkPrincipal(
      RandomNumberGenerator.GetString(FriendService.InviteAlphabet, LinkCodeLength), challengeId, userId, nowUtc,
      nowUtc + ChallengeRules.LinkLifetime));
    return made.Then(l => (ChallengeLinkPrincipal?)l, Errors.MapNone);
  }

  public async Task<Result<LinkPreview?>> PreviewLink(string code, DateTime nowUtc)
  {
    var resolved = await ResolveLink(code, nowUtc);
    if (resolved.IsFailure())
      return resolved.FailureOrDefault() is NotFoundException ? (LinkPreview?)null : resolved.FailureOrDefault();
    var (link, c) = resolved.Get();
    var inviter = c.Participants.FirstOrDefault(p => p.User.UserId == link.UserId)?.User;
    return new LinkPreview(inviter?.Username ?? c.Host.Username, c.Principal.Record, c.Members().Count,
      c.Full(), link.ExpiresAtUtc);
  }

  public async Task<Result<JoinPreview>> Preview(string userId, string code, DateTime nowUtc)
  {
    var resolved = await ResolveLink(code, nowUtc);
    if (resolved.IsFailure()) return resolved.FailureOrDefault();
    var (link, c) = resolved.Get();
    var inviter = c.Participants.FirstOrDefault(p => p.User.UserId == link.UserId)?.User ?? c.Host;
    var me = c.Participants.FirstOrDefault(p => p.User.UserId == userId);
    var strava = await entitlement.Allows(userId, StravaFeature);
    if (strava.IsFailure()) return strava.FailureOrDefault();
    return new JoinPreview(c, inviter, me?.Status, c.Full(), strava.Get(),
      link.ExpiresAtUtc);
  }

  public async Task<Result<JoinOutcome>> Join(string userId, string code, string timezone, bool? shareDone,
    DateTime nowUtc)
  {
    if (!TimeZoneInfo.TryFindSystemTimeZoneById(timezone ?? "", out _))
      return new InvalidRequestException("timezone", "Unknown time zone");
    var resolved = await ResolveLink(code, nowUtc);
    if (resolved.IsFailure()) return resolved.FailureOrDefault();
    var (link, c) = resolved.Get();
    var me = c.Participants.FirstOrDefault(p => p.User.UserId == userId);
    var ask = !c.Principal.Record.AutoLetIn && c.Principal.HostUserId != userId &&
              me?.Status != ParticipantStatus.Joined;
    var joined = await repo.Join(new JoinCommand
    {
      ChallengeId = c.Principal.Id,
      UserId = userId,
      Timezone = timezone!,
      InvitedByUserId = link.UserId,
      ShareDone = c.Principal.Record.AllowStrava ? shareDone : null,
      Ask = ask,
      NowUtc = nowUtc,
    });
    if (joined.IsFailure()) return joined;
    await AfterJoin(c.Principal.Id, userId, joined.Get(), false, nowUtc);
    return joined;
  }

  public async Task<Result<Unit?>> LetIn(string userId, Guid challengeId, string askerUserId, DateTime nowUtc)
  {
    var host = await Hosted(userId, challengeId);
    if (host.IsFailure()) return host.FailureOrDefault();
    if (host.Get() is not { } c) return (Unit?)null;
    var asker = c.Participants.FirstOrDefault(p => p.User.UserId == askerUserId && p.Status == ParticipantStatus.Asked);
    if (asker == null) return (Unit?)null;
    var joined = await repo.Join(new JoinCommand
    {
      ChallengeId = challengeId,
      UserId = askerUserId,
      Timezone = asker.Timezone,
      InvitedByUserId = asker.InvitedByUserId,
      ShareDone = asker.Record.ShareDone,
      RequireAsked = true,
      NowUtc = nowUtc,
    });
    if (joined.IsFailure()) return joined.FailureOrDefault();
    await AfterJoin(challengeId, askerUserId, joined.Get(), true, nowUtc);
    return new Unit();
  }

  public async Task<Result<Unit?>> NotNow(string userId, Guid challengeId, string askerUserId)
  {
    var host = await Hosted(userId, challengeId);
    if (host.IsFailure()) return host.FailureOrDefault();
    if (host.Get() == null) return (Unit?)null;
    var declined = await repo.Decline(challengeId, askerUserId);
    if (declined.IsFailure()) return declined.FailureOrDefault();
    return declined.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<int?>> AskFriends(string userId, Guid challengeId, List<string> friendUserIds,
    DateTime nowUtc)
  {
    var ids = friendUserIds.Where(id => !string.IsNullOrWhiteSpace(id) && id != userId).Distinct().ToList();
    if (ids.Count == 0 || ids.Count > ChallengeRules.MaxAsksAtOnce)
      return new InvalidRequestException("userIds", $"Ask 1 to {ChallengeRules.MaxAsksAtOnce} friends");
    var linked = await Link(userId, challengeId, nowUtc);
    if (linked.IsFailure()) return linked.FailureOrDefault();
    if (linked.Get() is not { } link) return (int?)null;
    if ((Challenge?)await repo.Get(challengeId) is not { } c) return (int?)null;
    if (c.Full()) return new ChallengeException(ChallengeError.QuestFull);
    var timezones = (Dictionary<string, string>)await repo.ListTimezones(ids);
    var me = c.Participants.First(p => p.User.UserId == userId);
    var asked = 0;
    foreach (var id in ids)
    {
      if (c.Participants.Any(p => p.User.UserId == id && p.Status is ParticipantStatus.Joined or ParticipantStatus.Asked))
        continue;
      var relation = await users.Relation(userId, id);
      if (relation.IsFailure()) return relation.FailureOrDefault();
      if (relation.Get() != FriendRelation.Friend) continue;
      var upserted = await repo.UpsertAsk(new ChallengeAskRecord(challengeId, userId, id, link.Code, nowUtc,
        link.ExpiresAtUtc, AskStatus.Pending));
      if (upserted.IsFailure()) return upserted.FailureOrDefault();
      if (!upserted.Get().New) continue;
      asked++;
      await Notify(id, new InboxNotificationRecord
      {
        Kind = InboxKinds.ChallengeAsk, Title = ChallengeTexts.AsksYou(me.User.Username),
        Body = c.Principal.Record.Name, ActorUserId = userId,
        Data = JsonSerializer.Serialize(new { challengeId, code = link.Code }, Json),
        DedupeKey = $"{InboxKinds.ChallengeAsk}:{challengeId}:{id}",
      }, upsert: true);
      await Enqueue(new QuestPushRecord
      {
        UserId = id, Kind = QuestPushKinds.Asked, ChallengeId = challengeId, ActorUserId = userId,
        Timezone = timezones.GetValueOrDefault(id, me.Timezone), NotBeforeUtc = nowUtc,
        DedupeKey = $"{QuestPushKinds.Asked}:{challengeId}:{id}",
      });
    }

    return asked;
  }

  public async Task<Result<List<QuestAsk>>> ListAsks(string userId, DateTime nowUtc)
  {
    var asks = await repo.ListAsks(userId, nowUtc);
    if (asks.IsFailure()) return asks.FailureOrDefault();
    var shown = new List<QuestAsk>();
    foreach (var ask in asks.Get())
    {
      if ((Challenge?)await repo.Get(ask.Record.ChallengeId) is not { } c) continue;
      if (c.Principal.Status is ChallengeStatus.Ended or ChallengeStatus.Cancelled) continue;
      if (c.Participants.Any(p => p.User.UserId == userId && p.Status != ParticipantStatus.Left)) continue;
      var from = c.Participants.FirstOrDefault(p =>
        p.User.UserId == ask.Record.FromUserId && p.Status == ParticipantStatus.Joined);
      if (from == null) continue;
      shown.Add(new QuestAsk(ask, c, from.User));
    }

    return shown;
  }

  public async Task<Result<Unit?>> NotNowAsk(string userId, Guid askId)
  {
    var set = await repo.SetAskStatus(askId, userId, AskStatus.NotNow);
    if (set.IsFailure()) return set.FailureOrDefault();
    return set.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<Unit?>> Leave(string userId, Guid challengeId, DateTime nowUtc)
  {
    var left = await repo.Leave(challengeId, userId, nowUtc);
    if (left.IsFailure()) return left.FailureOrDefault();
    return left.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<Unit?>> Cancel(string userId, Guid challengeId)
  {
    var host = await Hosted(userId, challengeId);
    if (host.IsFailure()) return host.FailureOrDefault();
    if (host.Get() is not { } c) return (Unit?)null;
    if (c.Principal.Status != ChallengeStatus.Waiting) return new ChallengeException(ChallengeError.Locked);
    var cancelled = await repo.Cancel(challengeId);
    if (cancelled.IsFailure()) return cancelled.FailureOrDefault();
    return cancelled.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<Guid?>> GoAgain(string userId, Guid challengeId, DateTime nowUtc)
  {
    var found = await repo.Get(challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    var c = found.Get();
    var me = c?.Participants.FirstOrDefault(p => p.User.UserId == userId && p.Status == ParticipantStatus.Joined);
    if (c == null || me == null) return (Guid?)null;
    if (c.Principal.NextId is { } existing) return existing;
    if (c.Principal.Status != ChallengeStatus.Ended)
      return new InvalidRequestException("challengeId", "A quest can go again once it ends");
    var tomorrow = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(me.Timezone)).AddDays(1);
    var next = await repo.GoAgain(challengeId, tomorrow, nowUtc);
    if (next.IsFailure()) return next.FailureOrDefault();
    return next.Get();
  }

  public async Task<Result<NudgeDelivery>> Nudge(string userId, Guid challengeId, string targetUserId, DateTime nowUtc)
  {
    var found = await repo.Get(challengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    var c = found.Get();
    var sender = c?.Participants.FirstOrDefault(p => p.User.UserId == userId && p.Taking);
    if (c == null || c.Participants.All(p => p.User.UserId != userId))
      return new NotFoundException("Quest not found", typeof(ChallengePrincipal), challengeId.ToString());
    var target = c.Participants.FirstOrDefault(p => p.User.UserId == targetUserId);
    string? reason = null;
    if (targetUserId == userId) reason = "self";
    else if (sender == null || target is not { Taking: true }) reason = "not_participant";
    else if (target.Record.Muted) reason = "muted";
    if (reason != null) return new ChallengeException(ChallengeError.NudgeNotAllowed) { Reason = reason };

    // The target's own today: Monday in Los Angeles can still be nudged while Singapore is on Tuesday.
    var date = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(target!.Timezone));
    var checks = await Checks(c, date, date);
    var status = c.Principal.Status == ChallengeStatus.Active && IsOn(c, target, date)
      ? StatusOn(target, date, checks, nowUtc)
      : MemberDayStatus.NotScheduled;
    reason = status switch
    {
      MemberDayStatus.Open => null,
      MemberDayStatus.Done => "done",
      MemberDayStatus.Protected => "protected",
      _ => "not_open",
    };
    if (reason != null) return new ChallengeException(ChallengeError.NudgeNotAllowed) { Reason = reason };

    var created = await repo.CreateNudge(new ChallengeNudgePrincipal(challengeId, targetUserId, date, userId,
      NudgeDelivery.Inbox, nowUtc));
    if (created.IsFailure()) return created.FailureOrDefault();
    if (!created.Get()) return new ChallengeException(ChallengeError.AlreadyNudged);

    await Notify(targetUserId, DayItem(c, date, ChallengeTexts.Nudged(sender!.User.Username),
      c.Principal.Record.Name, userId), upsert: true);
    return await Deliver(new QuestPushRecord
    {
      UserId = targetUserId, Kind = QuestPushKinds.Nudge, ChallengeId = challengeId, Date = date,
      ActorUserId = userId, Timezone = target.Timezone, NotBeforeUtc = nowUtc,
      DedupeKey = $"{QuestPushKinds.Nudge}:{challengeId}:{date:yyyy-MM-dd}:{targetUserId}",
    }, nowUtc);
  }

  public async Task OnCheckChanged(string userId, Guid habitId, DateOnly localDate, CheckStatus status,
    DateTime nowUtc)
  {
    // Only finishes (and undoing one) change what friends see.
    if (status is not (CheckStatus.Done or CheckStatus.Pending)) return;
    var c = (Challenge?)await repo.GetByHabit(habitId);
    if (c == null || c.Principal.Status != ChallengeStatus.Active) return;
    var taking = c.Members().Where(p => IsOn(c, p, localDate)).ToList();
    var checks = await Checks(c, localDate, localDate);
    var done = taking.Where(p => StatusOn(p, localDate, checks, nowUtc) == MemberDayStatus.Done).ToList();
    var bump = status == CheckStatus.Done;
    var name = c.Principal.Record.Name;
    foreach (var r in taking.Where(p => p.User.UserId != userId))
    {
      var finishers = done.Where(p => p.User.UserId != r.User.UserId).Select(p => p.User.Username).ToList();
      if (finishers.Count == 0) continue;
      var title = done.Count == taking.Count ? ChallengeTexts.EveryoneFinished : ChallengeTexts.Finished(finishers);
      await Notify(r.User.UserId,
        DayItem(c, localDate, title, $"{name} · {ChallengeTexts.Count(done.Count, taking.Count)}", userId),
        upsert: true, bump);
      if (!bump || r.Record.Muted || StatusOn(r, localDate, checks, nowUtc) != MemberDayStatus.Open) continue;
      var last = done.Count == taking.Count - 1;
      var kind = last ? QuestPushKinds.LastOne : QuestPushKinds.Finished;
      await Enqueue(new QuestPushRecord
      {
        UserId = r.User.UserId, Kind = kind, ChallengeId = c.Principal.Id, Date = localDate, Timezone = r.Timezone,
        NotBeforeUtc = nowUtc + FinishedWait,
        DedupeKey = $"{kind}:{c.Principal.Id}:{localDate:yyyy-MM-dd}:{r.User.UserId}",
      });
    }

    // After the pushes people see, so a failure here can't cost them those.
    foreach (var m in c.Members().Where(m => m.User.UserId != userId))
      await QueueFaces(m, c.Principal.Id, nowUtc);
  }

  public async Task<Result<int>> Tick(DateTime nowUtc)
  {
    var changed = 0;
    var live = (List<Challenge>)await repo.ListLive();
    foreach (var c in live)
    {
      try
      {
        if (c.Principal.Status == ChallengeStatus.Waiting) await QueueSendAgain(c, nowUtc);
        else
        {
          changed += await ConfirmDates(c, nowUtc);
          await QueueDaily(c, nowUtc);
        }
      }
      catch (Exception e)
      {
        // One quest's failure must not stop the rest; it is retried on the next tick.
        logger.LogError(e, "Quest tick failed for ChallengeId={ChallengeId}", c.Principal.Id);
      }
    }

    changed += await SendDuePushes(nowUtc);
    return changed;
  }

  // ---- views ----

  private async Task<QuestView> ToView(string userId, Challenge c, DateTime nowUtc)
  {
    var me = c.Participants.FirstOrDefault(p => p.User.UserId == userId);
    var myTz = me?.Timezone ?? "UTC";
    var today = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(myTz));
    var members = c.Members();
    var habitful = members.Where(p => p.HabitId != null).ToList();
    var checks = habitful.Count == 0 ? [] : await Checks(c, today.AddDays(-RestLookback), today.AddDays(1));
    var nudges = (List<ChallengeNudgePrincipal>)await repo.ListNudges(c.Principal.Id, today.AddDays(-1), today.AddDays(1));

    QuestToday? day = null;
    if (c.Principal.Status is ChallengeStatus.Active && c.Principal.IsScheduledOn(today))
    {
      var iTakePart = me is { Taking: true };
      var rows = habitful.Select(p =>
      {
        var status = IsOn(c, p, today) ? StatusOn(p, today, checks, nowUtc) : MemberDayStatus.NotScheduled;
        var shown = status == MemberDayStatus.Done ? "done" : Resting(c, p, today, checks, nowUtc) ? "resting" : "not_yet";
        var theirToday = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(p.Timezone));
        var nudged = nudges.Any(n => n.TargetUserId == p.User.UserId && n.Date == theirToday);
        var can = iTakePart && p.User.UserId != userId && status == MemberDayStatus.Open && theirToday == today &&
                  !nudged && !p.Record.Muted;
        return new MemberToday(p.User, shown, nudged, can);
      }).ToList();
      day = new QuestToday(today, rows.Count(r => r.Status == "done"), rows.Count, rows);
    }

    var myStatus = me is { HabitId: not null } && IsOn(c, me, today)
      ? StatusOn(me, today, checks, nowUtc)
      : MemberDayStatus.NotScheduled;
    var strava = await entitlement.Allows(userId, StravaFeature);
    var mine = new MyQuest(me?.Status, me?.HabitId, myTz, me?.Record ?? new ChallengeParticipantRecord(), today,
      me?.StartsOn, Name(myStatus), me?.StartsOn == today,
      me is { HabitId: not null } && Resting(c, me, today, checks, nowUtc),
      strava.IsSuccess() && strava.Get(), c.Principal.HostUserId == userId);

    var week = TeamStreak.WeekOf(today);
    var total = GracePool(c, week);
    var used = c.Principal.Status == ChallengeStatus.Waiting
      ? 0
      : ((List<ChallengeDayPrincipal>)await repo.ListDays(c.Principal.Id))
      .Where(d => TeamStreak.WeekOf(d.Date) == week).Sum(d => d.GraceUsed);
    int? dayNumber = c.Principal.StartDate is { } s
      ? Math.Clamp(today.DayNumber - s.DayNumber + 1, 1, c.Principal.Record.LengthDays)
      : null;
    var requests = c.Principal.HostUserId == userId
      ? c.Participants.Where(p => p.Status == ParticipantStatus.Asked).OrderBy(p => p.JoinedAtUtc).Select(p => p.User).ToList()
      : [];
    return new QuestView(c, mine, dayNumber, day, new GraceWeek(Math.Max(0, total - used), total), requests);
  }

  // ---- confirming ----

  // Confirms dates in order once every result is final, spending the group's grace days.
  private async Task<int> ConfirmDates(Challenge c, DateTime nowUtc)
  {
    var p = c.Principal;
    if (p.StartDate is not { } start || p.EndDate is not { } end) return 0;
    var from = p.Streak.ConfirmedThrough?.AddDays(1) ?? start;
    var latest = DateOnly.FromDateTime(nowUtc).AddDays(1);
    var to = latest < end ? latest : end;
    if (from > to) return 0;
    var checks = await Checks(c, from.AddDays(-RestLookback), to);

    var members = c.Participants.Where(x => x.StartsOn != null && x.HabitId != null &&
                                            x.Status is ParticipantStatus.Joined or ParticipantStatus.Left).ToList();
    var dates = new List<(DateOnly, List<MemberOutcome>)>();
    for (var d = from; d <= to; d = d.AddDays(1))
    {
      if (!p.IsScheduledOn(d)) continue;
      var outcomes = members.Where(m => IsOn(c, m, d))
        .Select(m => Outcome(c, m, d, checks, nowUtc)).ToList();
      dates.Add((d, outcomes));
    }

    var stored = (List<ChallengeDayPrincipal>)await repo.ListDays(p.Id);
    var graceLeft = dates.Select(d => TeamStreak.WeekOf(d.Item1)).Distinct().ToDictionary(w => w,
      w => GracePool(c, w) - stored.Where(s => TeamStreak.WeekOf(s.Date) == w).Sum(s => s.GraceUsed));
    var verdicts = TeamStreak.ConfirmInOrder(p.Streak, dates, graceLeft);
    if (verdicts.Count == 0) return 0;

    var through = verdicts[^1].Date;
    var lastScheduled = p.ScheduledDates().DefaultIfEmpty(end).Max();
    var status = through >= lastScheduled ? ChallengeStatus.Ended : p.Status;
    var saved = await repo.Confirm(new ConfirmDays(p.Id,
      new ChallengeStreak(verdicts[^1].StreakAfter, verdicts[^1].BestAfter, through), verdicts, status), nowUtc);
    if (!(bool)saved) return 0;

    var taking = c.Members().Where(m => m.HabitId != null).ToList();
    foreach (var v in verdicts)
    {
      if (v.Result == DayResult.Held) continue;
      var grew = v.Result is DayResult.EveryoneFinished or DayResult.Covered;
      var title = grew ? ChallengeTexts.InARow(v.StreakAfter) : ChallengeTexts.StartsAgain;
      foreach (var m in taking.Where(m => IsOn(c, m, v.Date)))
      {
        await Notify(m.User.UserId, DayItem(c, v.Date, title, p.Record.Name, null), upsert: true);
        if (grew)
          await Enqueue(new QuestPushRecord
          {
            UserId = m.User.UserId, Kind = QuestPushKinds.PlusOne, ChallengeId = p.Id, Date = v.Date,
            Timezone = m.Timezone, NotBeforeUtc = nowUtc,
            DedupeKey = $"{QuestPushKinds.PlusOne}:{p.Id}:{v.Date:yyyy-MM-dd}:{m.User.UserId}",
          });
      }
    }

    if (status == ChallengeStatus.Ended)
      foreach (var m in taking)
      {
        await Notify(m.User.UserId, new InboxNotificationRecord
        {
          Kind = InboxKinds.ChallengeResults,
          Title = ChallengeTexts.DidItTogether,
          Body = $"{p.Record.Name} · {ChallengeTexts.InARow(verdicts[^1].StreakAfter)}",
          Data = JsonSerializer.Serialize(new { challengeId = p.Id }, Json),
          DedupeKey = $"{InboxKinds.ChallengeResults}:{p.Id}",
        });
        await Enqueue(new QuestPushRecord
        {
          UserId = m.User.UserId, Kind = QuestPushKinds.Ended, ChallengeId = p.Id, Timezone = m.Timezone,
          NotBeforeUtc = nowUtc, DedupeKey = $"{QuestPushKinds.Ended}:{p.Id}:{m.User.UserId}",
        });
      }

    return verdicts.Count;
  }

  private MemberOutcome Outcome(Challenge c, ChallengeParticipantPrincipal m, DateOnly d, List<ChallengeCheck> checks,
    DateTime nowUtc)
  {
    var check = checks.FirstOrDefault(x => x.HabitId == m.HabitId && x.Date == d);
    var practice = d == m.StartsOn;
    var resting = Resting(c, m, d, checks, nowUtc);
    if (check == null)
    {
      // No check was ever opened (e.g. the scheduler never ran for it): missed once it has settled.
      var (_, deadline) = CheckWindow.For(d, CheckWindow.Resolve(m.Timezone));
      var settled = nowUtc >= deadline + settlePolicy.WaitFor(null) + TimeSpan.FromHours(1);
      return new MemberOutcome(m.User.UserId, settled ? MemberDayStatus.Missed : MemberDayStatus.Open, settled,
        practice, resting);
    }

    var final = check.Status != CheckStatus.Pending && nowUtc >= check.DeadlineUtc + settlePolicy.WaitFor(check.ProofKey);
    return new MemberOutcome(m.User.UserId, ToMemberStatus(check.Status), final, practice, resting);
  }

  // ---- timed pushes ----

  private async Task QueueSendAgain(Challenge c, DateTime nowUtc)
  {
    if (nowUtc - c.Principal.CreatedAtUtc < SendAgainAfter) return;
    var host = c.Participants.FirstOrDefault(p => p.User.UserId == c.Principal.HostUserId);
    if (host == null || host.Record.Muted) return;
    await Enqueue(new QuestPushRecord
    {
      UserId = host.User.UserId, Kind = QuestPushKinds.SendAgain, ChallengeId = c.Principal.Id,
      Timezone = host.Timezone, NotBeforeUtc = nowUtc, DedupeKey = $"{QuestPushKinds.SendAgain}:{c.Principal.Id}",
    });
  }

  // "Ends soon" 3 days before the end, and "Still open" at 8:30 pm (one push for all quests).
  private async Task QueueDaily(Challenge c, DateTime nowUtc)
  {
    var members = c.Members().Where(m => m.HabitId != null && !m.Record.Muted).ToList();
    if (members.Count == 0) return;
    List<ChallengeCheck>? checks = null;
    foreach (var m in members)
    {
      var tz = CheckWindow.Resolve(m.Timezone);
      var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
      var today = DateOnly.FromDateTime(local);
      if (c.Principal.EndDate is { } end && today == end.AddDays(-3))
        await Enqueue(new QuestPushRecord
        {
          UserId = m.User.UserId, Kind = QuestPushKinds.EndsSoon, ChallengeId = c.Principal.Id, Timezone = m.Timezone,
          NotBeforeUtc = nowUtc, DedupeKey = $"{QuestPushKinds.EndsSoon}:{c.Principal.Id}:{m.User.UserId}",
        });
      if (local.TimeOfDay < BuzzRules.StillOpenAt || !IsOn(c, m, today)) continue;
      checks ??= await Checks(c, today.AddDays(-1), today.AddDays(1));
      if (StatusOn(m, today, checks, nowUtc) != MemberDayStatus.Open) continue;
      await Enqueue(new QuestPushRecord
      {
        UserId = m.User.UserId, Kind = QuestPushKinds.StillOpen, Date = today, Timezone = m.Timezone,
        NotBeforeUtc = nowUtc, DedupeKey = $"{QuestPushKinds.StillOpen}:{m.User.UserId}:{today:yyyy-MM-dd}",
      });
    }
  }

  private async Task<int> SendDuePushes(DateTime nowUtc)
  {
    // A few at a time, so each claim's lease covers its sends even when FCM is slow.
    var sent = 0;
    for (var batch = 0; batch < PushBatches; batch++)
    {
      var due = (List<QuestPushPrincipal>)await repo.ClaimDuePushes(nowUtc, PushBatch);
      foreach (var push in due)
      {
        try
        {
          if (await SendOne(push, nowUtc) == NudgeDelivery.Push) sent++;
        }
        catch (Exception e)
        {
          logger.LogError(e, "Quest push {PushId} failed", push.Id);
        }
      }

      if (due.Count < PushBatch) break;
    }

    return sent;
  }

  private async Task<NudgeDelivery> Deliver(QuestPushRecord record, DateTime nowUtc)
  {
    var queued = await repo.EnqueuePush(record, nowUtc);
    if (queued.IsFailure() || queued.Get() is not { } push) return NudgeDelivery.Inbox;
    return await SendOne(push, nowUtc);
  }

  // One faces push in this window (FacesPush), or, when this window's is taken, one at the next
  // window's start.
  private async Task QueueFaces(ChallengeParticipantPrincipal member, Guid challengeId, DateTime nowUtc)
  {
    var window = FacesPush.WindowOf(nowUtc);
    foreach (var (w, notBefore) in new[] { (window, nowUtc), (window + 1, FacesPush.WindowStart(window + 1)) })
    {
      var queued = await repo.EnqueuePush(new QuestPushRecord
      {
        UserId = member.User.UserId, Kind = QuestPushKinds.Faces, ChallengeId = challengeId,
        Timezone = member.Timezone, NotBeforeUtc = notBefore, DedupeKey = FacesPush.DedupeKey(member.User.UserId, w),
      });
      if (queued.IsFailure())
      {
        logger.LogError(queued.FailureOrDefault(), "Queueing a faces push failed");
        return;
      }

      if (queued.Get() != null) return;
    }
  }

  private async Task Enqueue(QuestPushRecord record)
  {
    var queued = await repo.EnqueuePush(record);
    if (queued.IsFailure()) logger.LogError(queued.FailureOrDefault(), "Queueing a {Kind} push failed", record.Kind);
  }

  // Push: buzzed now. Held: waits for 8 am or the 2 hour gap. Inbox: arrived silently or dropped.
  private async Task<NudgeDelivery> SendOne(QuestPushPrincipal push, DateTime nowUtc)
  {
    var r = push.Record;
    if (r.Kind == QuestPushKinds.Faces) return await SendFaces(push, nowUtc);
    var composed = await Compose(r, nowUtc);
    if (composed is not { } m)
    {
      await repo.MarkPush(push, QuestPushStatus.Dropped, false, nowUtc);
      return NudgeDelivery.Inbox;
    }

    var tz = CheckWindow.Resolve(r.Timezone);
    // Decided, and a buzz reserved, under the person's lock: two of their pushes sent at once (a
    // nudge during the tick, or two pods in a deploy) can't both take the day's last buzz.
    var decision = (PushDecision)await repo.DecidePush(push, nowUtc, nowUtc.AddHours(-26),
      buzzes => BuzzRules.Decide(nowUtc, tz, m.Buzz, buzzes));
    if (!decision.Send) return NudgeDelivery.Held;

    var data = new Dictionary<string, string> { ["kind"] = $"quest_{r.Kind}" };
    if (r.ChallengeId is { } id) data["challengeId"] = id.ToString();
    if (r.Date is { } date) data["date"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var (title, body) = ChallengeTexts.Push(m.Title, m.Body);
    var report = await devices.Push(r.UserId, new PushMessage(title, body, data, PushTtl)
    {
      Silent = !decision.Buzz,
      ThreadId = r.ChallengeId?.ToString() ?? "quests",
      CollapseKey = $"{r.Kind}:{r.ChallengeId?.ToString() ?? r.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
      Category = r.Kind == QuestPushKinds.StillOpen ? "QUEST_OPEN" : null,
    });
    if (report.Phones == 0)
    {
      // No phone took it. FCM busy: again later, until QuestPushRetry gives up. It is in the inbox
      // either way, and counts toward no buzz limit.
      if (report.Retry && QuestPushRetry.Next(nowUtc, push.Retries, report.RetryAfter) is { } next)
      {
        await repo.RetryPush(push, next);
        return NudgeDelivery.Held;
      }

      await repo.MarkPush(push, QuestPushStatus.Undelivered, false, nowUtc);
      return NudgeDelivery.Inbox;
    }

    var buzzed = decision.Buzz;
    await repo.MarkPush(push, QuestPushStatus.Sent, buzzed, nowUtc);
    return buzzed ? NudgeDelivery.Push : NudgeDelivery.Inbox;
  }

  // Shows nothing, so it keeps no quiet hours, takes no buzz and ignores mute: it only wakes the app
  // to redraw its widget, with the faces of every quest the person is in today (FacesPush).
  private async Task<NudgeDelivery> SendFaces(QuestPushPrincipal push, DateTime nowUtc)
  {
    var r = push.Record;
    var quests = await FacesOf(r.UserId, r.ChallengeId, nowUtc);
    if (quests.Count == 0)
    {
      await repo.MarkPush(push, QuestPushStatus.Dropped, false, nowUtc);
      return NudgeDelivery.Inbox;
    }

    var data = new Dictionary<string, string>
    {
      ["kind"] = $"quest_{QuestPushKinds.Faces}",
      ["challengeId"] = (r.ChallengeId ?? Guid.Parse(quests[0].Id)).ToString(),
      ["quests"] = FacesPush.Serialize(quests),
      // When this snapshot was taken: the phone keeps the newest, as pushes may arrive out of order.
      ["at"] = nowUtc.ToString("O", CultureInfo.InvariantCulture),
    };
    var report = await devices.Push(r.UserId,
      new PushMessage("", "", data, FacesPush.Ttl) { DataOnly = true, CollapseKey = QuestPushKinds.Faces });
    if (report.Phones == 0 && report.Retry && QuestPushRetry.Next(nowUtc, push.Retries, report.RetryAfter) is { } next)
    {
      await repo.RetryPush(push, next);
      return NudgeDelivery.Held;
    }

    await repo.MarkPush(push, report.Phones == 0 ? QuestPushStatus.Undelivered : QuestPushStatus.Sent, false, nowUtc);
    return NudgeDelivery.Inbox;
  }

  // The person's active quests scheduled on their today, the changed one first.
  private async Task<List<FacesQuest>> FacesOf(string userId, Guid? changed, DateTime nowUtc)
  {
    var found = await repo.Search(new ChallengeSearch { UserId = userId });
    if (found.IsFailure()) return [];
    var faces = new List<FacesQuest>();
    foreach (var c in found.Get().Where(c => c.Principal.Status == ChallengeStatus.Active)
               .OrderBy(c => c.Principal.Id == changed ? 0 : 1))
    {
      var me = c.Members().FirstOrDefault(p => p.User.UserId == userId);
      if (me == null) continue;
      var today = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(me.Timezone));
      if (!c.Principal.IsScheduledOn(today)) continue;
      var checks = await Checks(c, today, today);
      bool Done(ChallengeParticipantPrincipal p) =>
        IsOn(c, p, today) && StatusOn(p, today, checks, nowUtc) == MemberDayStatus.Done;
      faces.Add(new FacesQuest(c.Principal.Id.ToString(), today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        c.Principal.Streak.Current, me.HabitId != null && Done(me),
        [.. c.Members().Where(p => p.HabitId != null).Select(p => new object[] { FacesPush.Letter(p.User.Username), Done(p) ? 1 : 0 })]));
      if (faces.Count == FacesPush.MaxQuests) break;
    }

    return faces;
  }

  private record Composed(string Title, string Body, bool Buzz);

  // The push's words from the quest as it is now; null when it no longer applies.
  private async Task<Composed?> Compose(QuestPushRecord r, DateTime nowUtc)
  {
    if (r.Kind == QuestPushKinds.StillOpen) return await ComposeStillOpen(r.UserId, nowUtc);
    if (r.ChallengeId is not { } id || (Challenge?)await repo.Get(id) is not { } c) return null;
    var name = c.Principal.Record.Name;
    var me = c.Participants.FirstOrDefault(p => p.User.UserId == r.UserId);
    var actor = c.Participants.FirstOrDefault(p => p.User.UserId == r.ActorUserId)?.User;
    if (r.Kind == QuestPushKinds.Asked)
      return me is null or { Status: ParticipantStatus.Left } && actor != null &&
             c.Principal.Status is ChallengeStatus.Waiting or ChallengeStatus.Active
        ? new Composed(ChallengeTexts.AsksYou(actor.Username), name, true)
        : null;
    if (me == null || (me.Record.Muted && r.Kind != QuestPushKinds.LetIn)) return null;
    switch (r.Kind)
    {
      case QuestPushKinds.Finished or QuestPushKinds.LastOne or QuestPushKinds.Nudge:
      {
        if (c.Principal.Status != ChallengeStatus.Active || r.Date is not { } d || !me.Taking) return null;
        var taking = c.Members().Where(p => IsOn(c, p, d)).ToList();
        var checks = await Checks(c, d, d);
        if (StatusOn(me, d, checks, nowUtc) != MemberDayStatus.Open) return null;
        if (r.Kind == QuestPushKinds.Nudge)
          return actor == null ? null : new Composed(ChallengeTexts.Nudged(actor.Username),
            ChallengeTexts.NudgeQuestion(c.Principal.Record.Habit), true);
        var done = taking.Where(p => StatusOn(p, d, checks, nowUtc) == MemberDayStatus.Done).ToList();
        if (done.Count == 0) return null;
        if (done.Count == taking.Count - 1) return new Composed(name, ChallengeTexts.EveryoneElseDone, true);
        return r.Kind == QuestPushKinds.LastOne
          ? null
          : new Composed(ChallengeTexts.Count(done.Count, taking.Count),
            ChallengeTexts.Names(done.Select(p => p.User.Username).ToList()), true);
      }
      case QuestPushKinds.PlusOne:
      {
        if (!me.Taking || r.Date is not { } d) return null;
        var day = ((List<ChallengeDayPrincipal>)await repo.ListDays(id)).FirstOrDefault(x => x.Date == d);
        if (day == null) return null;
        return new Composed(ChallengeTexts.InARowNow(day.StreakAfter), name,
          ChallengeRules.Milestones.Contains(day.StreakAfter));
      }
      case QuestPushKinds.EndsSoon:
        return c.Principal.Status == ChallengeStatus.Active && me.Taking
          ? new Composed(ChallengeTexts.ThreeDaysLeft, name, true)
          : null;
      case QuestPushKinds.WantsIn:
        return c.Principal.HostUserId == r.UserId && actor != null &&
               c.Participants.Any(p => p.User.UserId == r.ActorUserId && p.Status == ParticipantStatus.Asked)
          ? new Composed(ChallengeTexts.WantsIn(actor.Username), name, true)
          : null;
      case QuestPushKinds.Joined:
        return actor == null ? null : new Composed(ChallengeTexts.Joined(actor.Username),
          r.Date != null ? ChallengeTexts.StartsToday(name) : name, r.Date != null);
      case QuestPushKinds.LetIn:
        return me.Status == ParticipantStatus.Joined ? new Composed(ChallengeTexts.YoureIn, name, true) : null;
      case QuestPushKinds.SendAgain:
        return c.Principal.Status == ChallengeStatus.Waiting
          ? new Composed(ChallengeTexts.SendAgain, ChallengeTexts.IsWaiting(name), true)
          : null;
      case QuestPushKinds.Ended:
        return new Composed(ChallengeTexts.DidItTogether, name, true);
      default:
        return null;
    }
  }

  private async Task<Composed?> ComposeStillOpen(string userId, DateTime nowUtc)
  {
    var found = await repo.Search(new ChallengeSearch { UserId = userId });
    if (found.IsFailure()) return null;
    var open = new List<string>();
    foreach (var c in found.Get().Where(c => c.Principal.Status == ChallengeStatus.Active))
    {
      var me = c.Participants.FirstOrDefault(p => p.User.UserId == userId && p.Taking && !p.Record.Muted);
      if (me == null) continue;
      var today = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(me.Timezone));
      if (!IsOn(c, me, today)) continue;
      if (StatusOn(me, today, await Checks(c, today, today), nowUtc) == MemberDayStatus.Open)
        open.Add(c.Principal.Record.Name);
    }

    return open.Count switch
    {
      0 => null,
      1 => new Composed(ChallengeTexts.NeedsYou(open[0]), ChallengeTexts.StillOpen, true),
      _ => new Composed(ChallengeTexts.QuestsOpen(open.Count), ChallengeTexts.NeedsYou(open[0]), true),
    };
  }

  // ---- helpers ----

  // letIn: the host let them in after they asked.
  private async Task AfterJoin(Guid challengeId, string userId, JoinOutcome outcome, bool letIn, DateTime nowUtc)
  {
    if ((Challenge?)await repo.Get(challengeId) is not { } c) return;
    var joiner = c.Participants.First(p => p.User.UserId == userId);
    var name = c.Principal.Record.Name;
    var data = JsonSerializer.Serialize(new { challengeId }, Json);
    if (outcome.Status == ParticipantStatus.Asked)
    {
      var host = c.Participants.First(p => p.User.UserId == c.Principal.HostUserId);
      await Notify(host.User.UserId, new InboxNotificationRecord
      {
        Kind = InboxKinds.ChallengeRequest, Title = ChallengeTexts.WantsIn(joiner.User.Username), Body = name,
        ActorUserId = userId, Data = data, DedupeKey = $"{InboxKinds.ChallengeRequest}:{challengeId}:{userId}",
      });
      await Enqueue(new QuestPushRecord
      {
        UserId = host.User.UserId, Kind = QuestPushKinds.WantsIn, ChallengeId = challengeId, ActorUserId = userId,
        Timezone = host.Timezone, NotBeforeUtc = nowUtc,
        DedupeKey = $"{QuestPushKinds.WantsIn}:{challengeId}:{userId}:{nowUtc:yyyyMMdd}",
      });
      return;
    }

    if (outcome.Status != ParticipantStatus.Joined) return;
    // Strava consent asked on joining (and the host's, given at creation, once the quest starts).
    var consenting = outcome.Started ? c.Members() : [joiner];
    foreach (var m in consenting.Where(m => m is { HabitId: not null, Record.ShareDone: true }))
    {
      var applied = await ApplyStrava(m.User.UserId, c.Principal.Record, m.HabitId!.Value, true);
      if (applied.IsFailure())
      {
        logger.LogWarning(applied.FailureOrDefault(), "Strava tick for a quest habit of UserId={UserId} failed",
          m.User.UserId);
        await repo.UpdateMember(challengeId, m.User.UserId, m.Record with { ShareDone = false });
      }
    }

    if (c.Principal.HostUserId != userId)
      await Notify(userId, new InboxNotificationRecord
      {
        Kind = InboxKinds.ChallengeJoined, Title = ChallengeTexts.YoureIn, Body = name, Data = data,
        DedupeKey = $"{InboxKinds.ChallengeJoined}:{challengeId}:{userId}",
      });
    if (letIn)
      await Enqueue(new QuestPushRecord
      {
        UserId = userId, Kind = QuestPushKinds.LetIn, ChallengeId = challengeId, Timezone = joiner.Timezone,
        NotBeforeUtc = nowUtc, DedupeKey = $"{QuestPushKinds.LetIn}:{challengeId}:{userId}",
      });
    foreach (var m in c.Members().Where(m => m.User.UserId != userId))
    {
      await Notify(m.User.UserId, new InboxNotificationRecord
      {
        Kind = InboxKinds.ChallengeJoined, Title = ChallengeTexts.Joined(joiner.User.Username), Body = name,
        ActorUserId = userId, Data = data, DedupeKey = $"{InboxKinds.ChallengeJoined}:{challengeId}:{userId}",
      });
      // The first friend starts the quest: that one buzzes the host. Later joins arrive silently.
      var starts = outcome.Started && m.User.UserId == c.Principal.HostUserId;
      await Enqueue(new QuestPushRecord
      {
        UserId = m.User.UserId, Kind = QuestPushKinds.Joined, ChallengeId = challengeId, ActorUserId = userId,
        Date = starts ? c.Principal.StartDate : null, Timezone = m.Timezone, NotBeforeUtc = nowUtc,
        DedupeKey = $"{QuestPushKinds.Joined}:{challengeId}:{userId}:{m.User.UserId}",
      });
    }
  }

  // Turns the quest's Strava tick on (Strava proves the habit when an activity of the quest's
  // sport reaches the quest goal) or off (back to Check in). Old ticks stay.
  private async Task<Result<Unit>> ApplyStrava(string userId, ChallengeRecord record, Guid habitId, bool share)
  {
    if (!share)
    {
      var binding = await proofs.GetBinding(userId, habitId);
      if (binding.IsFailure()) return binding.FailureOrDefault();
      if (binding.Get() is not { Record.PluginKey: StravaProofPlugin.Key }) return new Unit();
      return (await proofs.Unbind(userId, habitId)).Then(_ => new Unit(), Errors.MapNone);
    }

    // Strava proves only that it was done, a distance or a time: a count goal (pages) never
    // completes from an activity.
    if (!StravaProofPlugin.Measures.Contains(ChallengeRules.MeasureOf(record.GoalUnit)))
      return new ChallengeException(ChallengeError.StravaNotAllowed) { Reason = "goal" };
    var settings = JsonSerializer.Serialize(new StravaSettings
    {
      SportTypes = ChallengeRules.SportTypes(record.Activity),
      MinDistanceM = record.GoalUnit switch
      {
        "km" => (double?)(record.GoalAmount * 1000m),
        "mi" => (double?)(record.GoalAmount * 1609.344m),
        "m" => (double?)record.GoalAmount,
        _ => null,
      },
      MinMovingTimeS = record.GoalUnit switch
      {
        "minutes" => (int?)(record.GoalAmount * 60m),
        "hours" => (int?)(record.GoalAmount * 3600m),
        _ => null,
      },
    }, Json);
    return (await proofs.Bind(userId, habitId, StravaProofPlugin.Key, settings)).Then(_ => new Unit(), Errors.MapNone);
  }

  private async Task<Result<Challenge?>> Visible(string userId, Guid challengeId)
  {
    var found = await repo.Get(challengeId);
    if (found.IsFailure()) return found;
    return found.Get() is { } c && c.Participants.Any(p => p.User.UserId == userId &&
                                                           p.Status is ParticipantStatus.Joined or ParticipantStatus.Asked)
      ? c
      : (Challenge?)null;
  }

  // The quest when the user hosts it; NotHost for another member, null otherwise.
  private async Task<Result<Challenge?>> Hosted(string userId, Guid challengeId)
  {
    var found = await repo.Get(challengeId);
    if (found.IsFailure()) return found;
    if (found.Get() is not { } c ||
        c.Participants.All(p => p.User.UserId != userId || p.Status != ParticipantStatus.Joined))
      return (Challenge?)null;
    return c.Principal.HostUserId == userId ? c : new ChallengeException(ChallengeError.NotHost);
  }

  private async Task<Result<(ChallengeLinkPrincipal, Challenge)>> ResolveLink(string code, DateTime nowUtc)
  {
    var normalized = (code ?? "").Trim().ToLowerInvariant();
    var link = await repo.GetLink(normalized);
    if (link.IsFailure()) return link.FailureOrDefault();
    if (link.Get() is not { } l) return new NotFoundException("Invite link not found", typeof(ChallengeLinkPrincipal), normalized);
    if (l.ExpiresAtUtc <= nowUtc) return new ChallengeException(ChallengeError.InviteExpired);
    var found = await repo.Get(l.ChallengeId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } c || c.Principal.Status == ChallengeStatus.Cancelled)
      return new NotFoundException("Invite link not found", typeof(ChallengeLinkPrincipal), normalized);
    if (c.Principal.Status == ChallengeStatus.Ended) return new ChallengeException(ChallengeError.JoinClosed);
    return (l, c);
  }

  private static InvalidRequestException? Validate(ChallengeRecord r, string timezone)
  {
    var errors = new Dictionary<string, string[]>();
    if (r.Name.Trim().Length is 0 or > ChallengeRules.NameMaxLength)
      errors["name"] = [$"Name must be 1 to {ChallengeRules.NameMaxLength} characters"];
    if (r.Habit.Trim().Length is 0 or > ChallengeRules.HabitMaxLength)
      errors["habit"] = [$"Habit must be 1 to {ChallengeRules.HabitMaxLength} characters"];
    if ((r.GoalAmount == null) != (r.GoalUnit == null))
      errors["goalUnit"] = ["Give both a goal amount and its unit, or neither"];
    else if (r.GoalAmount is { } a && (a <= 0 || a > ChallengeRules.MaxOwnGoal))
      errors["goalAmount"] = [$"The goal must be above 0 and at most {ChallengeRules.MaxOwnGoal}"];
    else if (r.GoalUnit is { } u && (u.Length is 0 or > ChallengeRules.GoalUnitMaxLength || u.Any(char.IsControl)))
      errors["goalUnit"] = [$"The unit must be 1 to {ChallengeRules.GoalUnitMaxLength} characters"];
    else if (r.Task.Length > ChallengeRules.TaskMaxLength)
      errors["habit"] = [$"The habit with its goal must be at most {ChallengeRules.TaskMaxLength} characters"];
    else if (r.AllowStrava && !StravaProofPlugin.Measures.Contains(ChallengeRules.MeasureOf(r.GoalUnit)))
      errors["goalUnit"] = ["Strava can only check a distance or time goal"];
    if (r.Activity != null && !ChallengeRules.Activities.Contains(r.Activity))
      errors["activity"] = ["Activity must be run, walk, ride or swim"];
    if (r.AllowStrava && r.Activity == null) errors["activity"] = ["Strava needs an activity"];
    if (r.DaysOfWeek.Length == 0 || r.DaysOfWeek.Any(d => !Enum.TryParse<DayOfWeek>(d, true, out _)))
      errors["daysOfWeek"] = ["Pick at least one day"];
    if (r.LengthDays is < ChallengeRules.MinLength or > ChallengeRules.MaxLength)
      errors["lengthDays"] = [$"Length must be {ChallengeRules.MinLength} to {ChallengeRules.MaxLength} days"];
    if (!TimeZoneInfo.TryFindSystemTimeZoneById(timezone ?? "", out _)) errors["timezone"] = ["Unknown time zone"];
    return errors.Count > 0 ? new InvalidRequestException(errors) : null;
  }

  private static ChallengeRecord Clean(ChallengeRecord r) => r with
  {
    Name = r.Name.Trim(),
    Habit = r.Habit.Trim(),
    Cover = string.IsNullOrWhiteSpace(r.Cover) ? null : r.Cover.Trim(),
    GoalUnit = CleanUnit(r.GoalUnit),
    DaysOfWeek = r.DaysOfWeek.Select(d => Enum.Parse<DayOfWeek>(d, true).ToString()).Distinct().ToArray(),
  };

  // A unit the app offers, in its own spelling ("Pages" is "pages"; older builds send "min"); any
  // other text is the host's custom unit, trimmed.
  private static string? CleanUnit(string? unit)
  {
    if (unit?.Trim() is not { } u) return null;
    if (u.Equals("min", StringComparison.OrdinalIgnoreCase)) return "minutes";
    return ChallengeRules.GoalUnits.FirstOrDefault(g => g.Equals(u, StringComparison.OrdinalIgnoreCase)) ?? u;
  }

  private static bool SameLocked(ChallengeRecord a, ChallengeRecord b) =>
    a.Habit == b.Habit && a.GoalAmount == b.GoalAmount && a.GoalUnit == b.GoalUnit && a.Activity == b.Activity &&
    a.LengthDays == b.LengthDays && a.AllowNfc == b.AllowNfc && a.AllowStrava == b.AllowStrava &&
    a.AllowGrace == b.AllowGrace &&
    a.DaysOfWeek.ToHashSet().SetEquals(b.DaysOfWeek);

  // A member's quest dates: from their first date until the day before they left.
  private static bool IsOn(Challenge c, ChallengeParticipantPrincipal m, DateOnly d) =>
    c.Principal.IsScheduledOn(d) && m.StartsOn is { } s && d >= s && (m.LeftOn == null || d < m.LeftOn);

  // The group's grace days for a week; none when the host turned them off.
  private static int GracePool(Challenge c, DateOnly week) =>
    c.Principal.Record.AllowGrace ? TeamStreak.GracePool(Spans(c), week) : 0;

  private static IEnumerable<(DateOnly, DateOnly?)> Spans(Challenge c) =>
    c.Participants.Where(p => p.StartsOn != null && p.Status is ParticipantStatus.Joined or ParticipantStatus.Left)
      .Select(p => (p.StartsOn!.Value, p.LeftOn));

  // Enough days back to find the last 3 scheduled dates (one a week at the least).
  private const int RestLookback = 7 * ChallengeRules.RestAfterMisses + 1;

  private static bool Resting(Challenge c, ChallengeParticipantPrincipal m, DateOnly d, List<ChallengeCheck> checks,
    DateTime nowUtc)
  {
    var earlier = new List<MemberDayStatus>();
    for (var x = d.AddDays(-1); x >= d.AddDays(-RestLookback) && earlier.Count < ChallengeRules.RestAfterMisses;
         x = x.AddDays(-1))
      if (IsOn(c, m, x))
        earlier.Add(StatusOn(m, x, checks, nowUtc));
    return TeamStreak.Resting(earlier);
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
    DayResult.Covered => "covered",
    DayResult.Held => "held",
    _ => "reset",
  };

  private async Task<List<ChallengeCheck>> Checks(Challenge c, DateOnly from, DateOnly to)
  {
    var habits = c.Participants.Where(p => p.HabitId != null).Select(p => p.HabitId!.Value).ToList();
    if (habits.Count == 0) return [];
    return (List<ChallengeCheck>)await repo.ListChecks(habits, from, to);
  }

  // One inbox item per quest and date for each member.
  private static InboxNotificationRecord DayItem(Challenge c, DateOnly date, string title, string body,
    string? actorUserId) => new()
    {
      Kind = InboxKinds.ChallengeDay,
      Title = title,
      Body = body,
      ActorUserId = actorUserId,
      Data = JsonSerializer.Serialize(new { challengeId = c.Principal.Id, date = date.ToString("yyyy-MM-dd") }, Json),
      DedupeKey = $"{InboxKinds.ChallengeDay}:{c.Principal.Id}:{date:yyyy-MM-dd}",
    };

  // Best effort, after the change is committed: a failed notification is logged, never undoing or
  // failing the request.
  private async Task Notify(string userId, InboxNotificationRecord record, bool upsert = false, bool bump = true)
  {
    try
    {
      var posted = upsert ? await inbox.Upsert(userId, record, bump) : await inbox.Post(userId, record);
      if (posted.IsFailure())
        logger.LogError(posted.FailureOrDefault(), "Inbox {Kind} to UserId={UserId} failed", record.Kind, userId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Inbox {Kind} to UserId={UserId} threw", record.Kind, userId);
    }
  }
}
