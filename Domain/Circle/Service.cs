using System.Security.Cryptography;
using System.Text.Json;
using CSharp_Result;
using Domain.Challenge;
using Domain.Exceptions;
using Domain.Friend;
using Domain.Notification;
using Microsoft.Extensions.Logging;

namespace Domain.Circle;

public record CircleOverview(List<CircleInvite> Invites, List<Circle> Circles);

// What the join screen shows for an invite or a link.
public record JoinPreview(JoinTarget Target, Circle Circle, FriendUser Inviter, bool IsMember,
  Challenge.Challenge? Challenge, ChallengeSlots Slots);

// What the public link page may show: never members.
public record LinkPreview(string CircleName, DateTime ExpiresAtUtc);

public interface ICircleService
{
  Task<Result<CirclePrincipal>> Create(string userId, CircleRecord record, List<string> inviteUserIds, DateTime nowUtc);

  // Null when the circle doesn't exist or the user isn't a member.
  Task<Result<Circle?>> Get(string userId, Guid circleId);
  Task<Result<CircleOverview>> Overview(string userId, DateTime nowUtc);

  // The owner sees pending invites; everyone else gets none.
  Task<Result<List<CircleInvite>>> PendingInvites(string userId, Circle circle, DateTime nowUtc);

  Task<Result<CirclePrincipal?>> Update(string userId, Guid circleId, CircleRecord record);
  Task<Result<List<CircleInvite>>> Invite(string userId, Guid circleId, List<string> userIds, Guid? challengeId,
    DateTime nowUtc);
  Task<Result<Unit?>> CancelInvite(string userId, Guid circleId, Guid inviteId);

  Task<Result<CircleLinkPrincipal>> GetLink(string userId, Guid circleId, Guid? challengeId, DateTime nowUtc);
  Task<Result<CircleLinkPrincipal>> ResetLink(string userId, Guid circleId, Guid? challengeId, DateTime nowUtc);

  // Null for an unknown, expired or reset code, without saying which.
  Task<Result<LinkPreview?>> PreviewLink(string code, DateTime nowUtc);

  Task<Result<JoinPreview>> Preview(string userId, JoinTicket ticket, DateTime nowUtc);

  // habit null: the circle only. Otherwise the circle and the ticket's challenge together.
  Task<Result<JoinOutcome>> Join(string userId, JoinTicket ticket, Guid? challengeId, ChallengeHabitChoice? habit,
    DateTime nowUtc);

  Task<Result<Unit?>> DeclineInvite(string userId, Guid inviteId);
}

public class CircleService(
  ICircleRepository repo,
  IFriendRepository users,
  IChallengeService challenges,
  IInboxService inbox,
  ILogger<CircleService> logger
) : ICircleService
{
  public const int LinkCodeLength = 10;

  public async Task<Result<CirclePrincipal>> Create(string userId, CircleRecord record, List<string> inviteUserIds,
    DateTime nowUtc)
  {
    var created = await repo.Create(userId, record with { Name = record.Name.Trim() });
    if (created.IsFailure()) return created;
    if (inviteUserIds.Count > 0)
    {
      var invited = await Invite(userId, created.Get().Id, inviteUserIds, null, nowUtc);
      if (invited.IsFailure()) return invited.FailureOrDefault();
    }

    return created;
  }

  public async Task<Result<Circle?>> Get(string userId, Guid circleId)
  {
    var circle = await repo.Get(circleId);
    if (circle.IsFailure()) return circle;
    return circle.Get() is { } c && c.Members.Any(m => m.User.UserId == userId) ? c : (Circle?)null;
  }

  public async Task<Result<CircleOverview>> Overview(string userId, DateTime nowUtc)
  {
    var invites = await repo.ListPendingInvites(userId, null, nowUtc);
    if (invites.IsFailure()) return invites.FailureOrDefault();
    var circles = await repo.Search(new CircleSearch { UserId = userId });
    if (circles.IsFailure()) return circles.FailureOrDefault();
    return new CircleOverview(invites.Get(), circles.Get());
  }

  public async Task<Result<List<CircleInvite>>> PendingInvites(string userId, Circle circle, DateTime nowUtc)
  {
    if (circle.Principal.OwnerUserId != userId) return new List<CircleInvite>();
    return await repo.ListPendingInvites(null, circle.Principal.Id, nowUtc);
  }

  public async Task<Result<CirclePrincipal?>> Update(string userId, Guid circleId, CircleRecord record)
  {
    var owned = await Owned(userId, circleId);
    if (owned.IsFailure()) return owned.FailureOrDefault();
    if (owned.Get() == null) return (CirclePrincipal?)null;
    return await repo.Update(circleId, record with { Name = record.Name.Trim() });
  }

  public async Task<Result<List<CircleInvite>>> Invite(string userId, Guid circleId, List<string> userIds,
    Guid? challengeId, DateTime nowUtc)
  {
    var owned = await Owned(userId, circleId);
    if (owned.IsFailure()) return owned.FailureOrDefault();
    if (owned.Get() is not { } circle)
      return new NotFoundException("Circle not found", typeof(CirclePrincipal), circleId.ToString());

    var ids = userIds.Where(id => id != userId).Distinct().ToList();
    var notMembers = ids.Where(id => circle.Members.All(m => m.User.UserId != id)).ToList();
    if (notMembers.Count > 0 && circle.Members.Count >= CircleRules.MaxMembers)
      return new ChallengeException(ChallengeError.CircleFull);
    foreach (var id in notMembers)
    {
      var user = await users.GetUser(id);
      if (user.IsFailure()) return user.FailureOrDefault();
      if (user.Get() == null) return new NotFoundException("User not found", typeof(FriendUser), id);
    }

    Challenge.Challenge? challenge = null;
    if (challengeId is { } chId)
    {
      var found = await challenges.Get(userId, chId);
      if (found.IsFailure()) return found.FailureOrDefault();
      challenge = found.Get();
      if (challenge == null || challenge.Principal.CircleId != circleId)
        return new NotFoundException("Challenge not found", typeof(ChallengePrincipal), chId.ToString());
      if (challenge.Principal.Status != ChallengeStatus.Upcoming || nowUtc >= challenge.Principal.JoinDeadlineUtc)
        return new ChallengeException(ChallengeError.JoinClosed);
    }

    var created = await repo.CreateInvites(circleId, userId,
      notMembers.Select(id => new CircleInviteRecord { InviteeUserId = id, ChallengeId = challengeId }).ToList(),
      nowUtc + CircleRules.InviteLifetime);
    if (created.IsFailure()) return created;
    if (challenge != null)
    {
      // Members already in the circle are invited to the challenge itself.
      var members = ids.Except(notMembers).ToList();
      var added = await challenges.InviteMembers(userId, challenge.Principal.Id, members);
      if (added.IsFailure()) return added.FailureOrDefault();
      var addedNew = await challenges.InviteMembers(userId, challenge.Principal.Id,
        created.Get().Select(i => i.Invitee.UserId).ToList(), notify: false);
      if (addedNew.IsFailure()) return addedNew.FailureOrDefault();
    }

    foreach (var invite in created.Get()) await NotifyInvite(invite, circle, challenge);
    return created;
  }

  public async Task<Result<Unit?>> CancelInvite(string userId, Guid circleId, Guid inviteId)
  {
    var owned = await Owned(userId, circleId);
    if (owned.IsFailure()) return owned.FailureOrDefault();
    var invite = await repo.GetInvite(inviteId);
    if (invite.IsFailure()) return invite.FailureOrDefault();
    if (owned.Get() == null || invite.Get() is not { } i || i.Principal.CircleId != circleId) return (Unit?)null;
    var cancelled = await repo.ResolveInvite(inviteId, CircleInviteStatus.Cancelled);
    if (cancelled.IsFailure()) return cancelled.FailureOrDefault();
    return cancelled.Get() ? new Unit() : (Unit?)null;
  }

  public async Task<Result<CircleLinkPrincipal>> GetLink(string userId, Guid circleId, Guid? challengeId,
    DateTime nowUtc)
  {
    var checkedLink = await CheckLinkTarget(userId, circleId, challengeId, nowUtc);
    if (checkedLink.IsFailure()) return checkedLink.FailureOrDefault();
    var live = await repo.GetLiveLink(circleId, challengeId, nowUtc);
    if (live.IsFailure()) return live.FailureOrDefault();
    if (live.Get() is { } link) return link;
    return await NewLink(circleId, challengeId, nowUtc);
  }

  public async Task<Result<CircleLinkPrincipal>> ResetLink(string userId, Guid circleId, Guid? challengeId,
    DateTime nowUtc)
  {
    var checkedLink = await CheckLinkTarget(userId, circleId, challengeId, nowUtc);
    if (checkedLink.IsFailure()) return checkedLink.FailureOrDefault();
    var revoked = await repo.RevokeLinks(circleId, nowUtc);
    if (revoked.IsFailure()) return revoked.FailureOrDefault();
    return await NewLink(circleId, challengeId, nowUtc);
  }

  public async Task<Result<LinkPreview?>> PreviewLink(string code, DateTime nowUtc)
  {
    var link = await repo.GetLink(Normalize(code));
    if (link.IsFailure()) return link.FailureOrDefault();
    if (link.Get() is not { RevokedAtUtc: null } l || l.ExpiresAtUtc <= nowUtc) return (LinkPreview?)null;
    var circle = await repo.Get(l.CircleId);
    if (circle.IsFailure()) return circle.FailureOrDefault();
    return circle.Get() is { } c ? new LinkPreview(c.Principal.Record.Name, l.ExpiresAtUtc) : (LinkPreview?)null;
  }

  public async Task<Result<JoinPreview>> Preview(string userId, JoinTicket ticket, DateTime nowUtc)
  {
    var target = await Resolve(userId, ticket, nowUtc);
    if (target.IsFailure()) return target.FailureOrDefault();
    var t = target.Get();
    var circle = await repo.Get(t.CircleId);
    if (circle.IsFailure()) return circle.FailureOrDefault();
    if (circle.Get() is not { } c) return new ChallengeException(ChallengeError.InviteCancelled);
    var inviter = await users.GetUser(t.InviterUserId);
    if (inviter.IsFailure()) return inviter.FailureOrDefault();

    Challenge.Challenge? challenge = null;
    if (t.ChallengeId is { } chId)
    {
      var found = await challenges.GetAny(chId);
      if (found.IsFailure()) return found.FailureOrDefault();
      challenge = found.Get();
    }

    var slots = await challenges.Slots(userId);
    if (slots.IsFailure()) return slots.FailureOrDefault();
    return new JoinPreview(t, c, inviter.Get() ?? c.Owner, c.Members.Any(m => m.User.UserId == userId), challenge,
      slots.Get());
  }

  public async Task<Result<JoinOutcome>> Join(string userId, JoinTicket ticket, Guid? challengeId,
    ChallengeHabitChoice? habit, DateTime nowUtc)
  {
    var target = await Resolve(userId, ticket, nowUtc);
    if (target.IsFailure()) return target.FailureOrDefault();
    var t = target.Get();
    if (habit != null && (t.ChallengeId == null || (challengeId != null && challengeId != t.ChallengeId)))
      return new InvalidRequestException("challenge", "This invite has no such challenge");
    if (habit == null)
      return await repo.Join(new JoinCommand
      {
        UserId = userId, CircleId = t.CircleId, InviteId = t.InviteId, NowUtc = nowUtc
      });
    return await challenges.JoinThroughCircle(userId, t, habit, nowUtc);
  }

  public async Task<Result<Unit?>> DeclineInvite(string userId, Guid inviteId)
  {
    var invite = await repo.GetInvite(inviteId);
    if (invite.IsFailure()) return invite.FailureOrDefault();
    if (invite.Get() is not { } i || i.Invitee.UserId != userId) return (Unit?)null;
    var resolved = await repo.ResolveInvite(inviteId, CircleInviteStatus.Declined);
    if (resolved.IsFailure()) return resolved.FailureOrDefault();
    if (i.Principal.Record.ChallengeId is { } chId)
    {
      var declined = await challenges.Decline(userId, chId);
      if (declined.IsFailure()) return declined.FailureOrDefault();
    }

    return new Unit();
  }

  // The invite or link behind a ticket, checked: still pending, the invitee's own, not expired or reset.
  private async Task<Result<JoinTarget>> Resolve(string userId, JoinTicket ticket, DateTime nowUtc)
  {
    if ((ticket.InviteId == null) == string.IsNullOrWhiteSpace(ticket.Code))
      return new InvalidRequestException("inviteId", "Give exactly one of inviteId or code");

    if (ticket.InviteId is { } inviteId)
    {
      var invite = await repo.GetInvite(inviteId);
      if (invite.IsFailure()) return invite.FailureOrDefault();
      if (invite.Get() is not { } i || i.Invitee.UserId != userId)
        return new NotFoundException("Invite not found", typeof(CircleInvitePrincipal), inviteId.ToString());
      if (i.Principal.Status != CircleInviteStatus.Pending) return new ChallengeException(ChallengeError.InviteCancelled);
      if (i.Principal.ExpiresAtUtc <= nowUtc) return new ChallengeException(ChallengeError.InviteExpired);
      return new JoinTarget(i.Principal.CircleId, i.Principal.Record.ChallengeId, i.Principal.Id, null,
        i.Principal.InviterUserId);
    }

    var code = Normalize(ticket.Code!);
    var link = await repo.GetLink(code);
    if (link.IsFailure()) return link.FailureOrDefault();
    if (link.Get() is not { } l)
      return new NotFoundException("Invite link not found", typeof(CircleLinkPrincipal), code);
    if (l.RevokedAtUtc != null) return new ChallengeException(ChallengeError.InviteLinkRevoked);
    if (l.ExpiresAtUtc <= nowUtc) return new ChallengeException(ChallengeError.InviteExpired);
    var circle = await repo.Get(l.CircleId);
    if (circle.IsFailure()) return circle.FailureOrDefault();
    if (circle.Get() is not { } c) return new ChallengeException(ChallengeError.InviteLinkRevoked);
    return new JoinTarget(l.CircleId, l.Record.ChallengeId, null, code, c.Principal.OwnerUserId);
  }

  private async Task<Result<Unit>> CheckLinkTarget(string userId, Guid circleId, Guid? challengeId, DateTime nowUtc)
  {
    var owned = await Owned(userId, circleId);
    if (owned.IsFailure()) return owned.FailureOrDefault();
    if (owned.Get() == null)
      return new NotFoundException("Circle not found", typeof(CirclePrincipal), circleId.ToString());
    if (challengeId is not { } chId) return new Unit();

    var found = await challenges.Get(userId, chId);
    if (found.IsFailure()) return found.FailureOrDefault();
    if (found.Get() is not { } ch || ch.Principal.CircleId != circleId)
      return new NotFoundException("Challenge not found", typeof(ChallengePrincipal), chId.ToString());
    if (ch.Principal.Status != ChallengeStatus.Upcoming || nowUtc >= ch.Principal.JoinDeadlineUtc)
      return new ChallengeException(ChallengeError.JoinClosed);
    // Anyone could open the link, so allow for the time zone that reaches midnight first.
    if (!ChallengeTiming.StartsInTime(ch.Principal.Record.StartDate, [ChallengeRules.EarliestTimezone], nowUtc))
      return new ChallengeException(ChallengeError.StartTooSoon)
      {
        EarliestStartDate = ChallengeTiming.EarliestStart(ch.Principal.Record.DaysOfWeek,
          [ChallengeRules.EarliestTimezone], nowUtc)
      };
    return new Unit();
  }

  private Task<Result<CircleLinkPrincipal>> NewLink(Guid circleId, Guid? challengeId, DateTime nowUtc) =>
    repo.CreateLink(circleId, RandomNumberGenerator.GetString(FriendService.InviteAlphabet, LinkCodeLength),
      new CircleLinkRecord { ChallengeId = challengeId }, nowUtc + CircleRules.InviteLifetime);

  // The circle when the user owns it; NotCircleOwner for a member, null otherwise.
  private async Task<Result<Circle?>> Owned(string userId, Guid circleId)
  {
    var circle = await Get(userId, circleId);
    if (circle.IsFailure()) return circle;
    if (circle.Get() is { } c && c.Principal.OwnerUserId != userId)
      return new ChallengeException(ChallengeError.NotCircleOwner);
    return circle;
  }

  private static string Normalize(string code) => code.Trim().ToLowerInvariant();

  private async Task NotifyInvite(CircleInvite invite, Circle circle, Challenge.Challenge? challenge)
  {
    var inviter = circle.Members.FirstOrDefault(m => m.User.UserId == invite.Principal.InviterUserId)?.User
                  ?? circle.Owner;
    var what = challenge == null
      ? circle.Principal.Record.Name
      : $"{circle.Principal.Record.Name} and {challenge.Principal.Record.Task}";
    await Notify(logger, inbox, invite.Invitee.UserId, new InboxNotificationRecord
    {
      Kind = InboxKinds.CircleInvite,
      Title = $"{inviter.Username} invited you",
      Body = $"Join {what}",
      ActorUserId = inviter.UserId,
      Data = JsonSerializer.Serialize(new
      {
        inviteId = invite.Principal.Id, circleId = circle.Principal.Id, challengeId = challenge?.Principal.Id
      }),
      DedupeKey = $"{InboxKinds.CircleInvite}:{invite.Principal.Id}",
    });
  }

  // Best effort, after the change is committed: a failed notification is logged, never undoing or
  // failing the request (as FriendService does).
  internal static async Task Notify(ILogger logger, IInboxService inbox, string userId, InboxNotificationRecord record,
    bool upsert = false, bool bump = true)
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
