using CSharp_Result;
using Domain.Check;

namespace Domain.Challenge;

// Joining through a link (or the host letting someone in). Ask: the host lets them in later.
// RequireAsked: only someone who asked can be let in.
public record JoinCommand
{
  public required Guid ChallengeId { get; init; }
  public required string UserId { get; init; }
  public required string Timezone { get; init; }
  public string? InvitedByUserId { get; init; }
  public bool? ShareDone { get; init; }
  public bool Ask { get; init; }
  public bool RequireAsked { get; init; }
  public required DateTime NowUtc { get; init; }
}

// Started: this join started the quest (the first friend).
public record JoinOutcome(Guid ChallengeId, ParticipantStatus Status, Guid? HabitId, bool Started);

// A member's check on a quest date, with what decides when it is final.
public record ChallengeCheck(Guid HabitId, DateOnly Date, CheckStatus Status, DateTime OpensAtUtc, DateTime DeadlineUtc,
  string? ProofKey);

// The results of confirming dates: the new streak, each date, and the status.
public record ConfirmDays(Guid ChallengeId, ChallengeStreak Streak, List<DayVerdict> Days, ChallengeStatus Status);

public interface IChallengeRepository
{
  // Creates the quest with its host as the first member. Habits come when it starts.
  Task<Result<ChallengePrincipal>> Create(string hostUserId, ChallengeRecord record, string hostTimezone,
    DateTime nowUtc);

  Task<Result<Challenge?>> Get(Guid id);

  // Quests the user is in or asked to join (not left, not declined, not cancelled), newest first.
  Task<Result<List<Challenge>>> Search(ChallengeSearch search);

  Task<Result<bool>> UpdateRecord(Guid id, ChallengeRecord record);

  // Under the quest's lock: QuestFull past 20, JoinClosed once ended. The first friend starts the
  // quest (start date: the host's local date) and creates the host's habit too. Joining twice
  // returns the first result without a second habit.
  Task<Result<JoinOutcome>> Join(JoinCommand command);

  // Asked -> Declined.
  Task<Result<bool>> Decline(Guid challengeId, string userId);

  Task<Result<bool>> UpdateMember(Guid challengeId, string userId, ChallengeParticipantRecord record);

  // Joined -> Left: deletes the habit and its open checks. A leaving host passes the quest to the
  // friend who joined first; the last one out ends it (or cancels it before the start).
  Task<Result<bool>> Leave(Guid challengeId, string userId, DateTime nowUtc);

  // Waiting -> Cancelled.
  Task<Result<bool>> Cancel(Guid challengeId);

  // Go again: the next quest with the same friends, goal and streak, starting on start. Returns
  // the existing next quest when there is one.
  Task<Result<Guid>> GoAgain(Guid fromId, DateOnly start, DateTime nowUtc);

  // Waiting and active quests, for the tick.
  Task<Result<List<Challenge>>> ListLive();

  Task<Result<List<ChallengeCheck>>> ListChecks(List<Guid> habitIds, DateOnly from, DateOnly to);

  // Saves confirmed dates, the streak and the status, unless another worker confirmed them first.
  Task<Result<bool>> Confirm(ConfirmDays confirm, DateTime nowUtc);

  Task<Result<List<ChallengeDayPrincipal>>> ListDays(Guid challengeId);

  // One nudge per person per date: false when someone already nudged them.
  Task<Result<bool>> CreateNudge(ChallengeNudgePrincipal nudge);
  Task<Result<List<ChallengeNudgePrincipal>>> ListNudges(Guid challengeId, DateOnly from, DateOnly to);

  // The quest of the habit (null for personal habits).
  Task<Result<Challenge?>> GetByHabit(Guid habitId);

  // The member's live link (not expired), or null.
  Task<Result<ChallengeLinkPrincipal?>> GetLiveLink(Guid challengeId, string userId, DateTime nowUtc);
  Task<Result<ChallengeLinkPrincipal>> CreateLink(ChallengeLinkPrincipal link);
  Task<Result<ChallengeLinkPrincipal?>> GetLink(string code);

  // Asks: New is true when this friend was not already asked (pending) for the quest.
  Task<Result<(ChallengeAskPrincipal Ask, bool New)>> UpsertAsk(ChallengeAskRecord record);
  Task<Result<List<ChallengeAskPrincipal>>> ListAsks(string toUserId, DateTime nowUtc);
  Task<Result<bool>> SetAskStatus(Guid askId, string toUserId, AskStatus status);

  // Adds the push unless one with its DedupeKey exists (null then).
  Task<Result<QuestPushPrincipal?>> EnqueuePush(QuestPushRecord record);
  Task<Result<List<QuestPushPrincipal>>> ListDuePushes(DateTime nowUtc, int limit);

  // FCM could not take it: count the retry and wait until notBeforeUtc.
  Task<Result<Unit>> RetryPush(Guid id, DateTime notBeforeUtc);
  Task<Result<List<DateTime>>> ListBuzzes(string userId, DateTime sinceUtc);
  Task<Result<Unit>> MarkPush(Guid id, QuestPushStatus status, bool buzzed, DateTime atUtc);
  Task<Result<Unit>> DelayPush(Guid id, DateTime notBeforeUtc);

  // Profile timezones of the given users (missing when they have none).
  Task<Result<Dictionary<string, string>>> ListTimezones(List<string> userIds);
}
