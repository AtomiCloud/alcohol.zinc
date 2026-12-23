using CSharp_Result;

namespace Domain.Notification;

// What a notification is about; the app picks its icon and tap action from this.
public static class InboxKinds
{
  public const string FriendRequest = "friend_request"; // Actor asked to be your friend
  public const string FriendRequestResolved = "friend_request_resolved";
  public const string FriendAccepted = "friend_accepted"; // Actor accepted your request or invite
  public const string FriendMissed = "friend_missed"; // Actor missed a habit you watch
  public const string FreezePolicy = "freeze_policy"; // Once: your freeze balance under the starter-weekly policy
  public const string CharityDecommissioned = "charity_decommissioned"; // A charity your habits give to no longer takes donations
  public const string CircleInvite = "circle_invite"; // Actor invited you to a circle (and maybe a challenge)
  public const string ChallengeInvite = "challenge_invite"; // Actor invited you to a challenge in your circle
  public const string ChallengeDay = "challenge_day"; // One item per challenge and date: progress, nudges, streak
  public const string ChallengeStarted = "challenge_started";
  public const string ChallengeCancelled = "challenge_cancelled";
  public const string ChallengeGraceUsed = "challenge_grace_used"; // Only to the member whose grace day was used
  public const string ChallengeResults = "challenge_results";
  public const string CircleRemoved = "circle_removed";
  public const string CircleOwner = "circle_owner";
  public const string StravaDone = "strava_done"; // One per habit and day: Strava completed it (kept 7 days)
}

public record InboxNotificationRecord
{
  public required string Kind { get; init; }
  public required string Title { get; init; }
  public required string Body { get; init; }

  // The user who caused it (null for system notifications). Deleting their account deletes it.
  public string? ActorUserId { get; init; }

  // JSON the app uses for the tap action, e.g. {"habitId":"…","date":"2026-01-05"}.
  public string? Data { get; init; }

  // Posting the same key to the same user twice records it once (outbox retries).
  public string? DedupeKey { get; init; }
  public Guid? FriendRequestId { get; init; }
}

public record InboxFriendRequest(Guid? RequestId, string Status, DateTime? ResolvedAtUtc);

public record InboxNotificationPrincipal
{
  public required Guid Id { get; init; }
  public required string UserId { get; init; }
  public required DateTime CreatedAtUtc { get; init; }

  // Last time Upsert rewrote it (CreatedAtUtc until then). The inbox lists newest updates first.
  public required DateTime UpdatedAtUtc { get; init; }
  public DateTime? ReadAtUtc { get; init; }
  public required InboxNotificationRecord Record { get; init; }
  public InboxFriendRequest? FriendRequest { get; init; }

  // True only on what Post or Upsert returns when that call created the row (not a dedupe or update).
  public bool Created { get; init; }
}

public record InboxSearch
{
  public required string UserId { get; init; }
  public bool UnreadOnly { get; init; }
  public int Limit { get; init; } = 20;
  public int Skip { get; init; }
}

// The in-app inbox. Post is the one way any feature notifies a user, so push delivery
// (Firebase) can later hook in here without touching the callers.
public interface IInboxService
{
  // The posted notification, or the existing one when its DedupeKey was already posted.
  Task<Result<InboxNotificationPrincipal>> Post(string userId, InboxNotificationRecord record);

  // Keeps one notification per DedupeKey (required), e.g. one per challenge and date. A new key is
  // posted; an existing one gets the new kind, title, body and data. bump: it also moves to the top
  // and becomes unread again; without it (an undo) only the text changes.
  Task<Result<InboxNotificationPrincipal>> Upsert(string userId, InboxNotificationRecord record, bool bump);

  // Rewrites the text and data of the notification with record's DedupeKey, without moving it or
  // marking it unread. False when there is none (nothing is created).
  Task<Result<bool>> Rewrite(string userId, InboxNotificationRecord record);

  // Most recently updated first.
  Task<Result<List<InboxNotificationPrincipal>>> Search(InboxSearch search);

  Task<Result<int>> UnreadCount(string userId);

  // Null when the notification isn't the user's.
  Task<Result<Unit?>> MarkRead(string userId, Guid id);

  Task<Result<int>> MarkAllRead(string userId);
}

public interface IInboxRepository
{
  Task<Result<InboxNotificationPrincipal>> Create(string userId, InboxNotificationRecord record);
  Task<Result<InboxNotificationPrincipal>> Upsert(string userId, InboxNotificationRecord record, bool bump,
    DateTime atUtc);
  Task<Result<bool>> Rewrite(string userId, InboxNotificationRecord record);
  Task<Result<List<InboxNotificationPrincipal>>> Search(InboxSearch search);
  Task<Result<int>> UnreadCount(string userId);
  Task<Result<Unit?>> MarkRead(string userId, Guid id, DateTime atUtc);
  Task<Result<int>> MarkAllRead(string userId, DateTime atUtc);
}
