namespace Domain.Challenge;

// Every expected refusal of the quest features. The API maps each to its problem.
public enum ChallengeError
{
  QuestFull,
  InviteExpired,
  JoinClosed,
  NotHost,
  Locked,
  HabitLocked,
  AlreadyNudged,
  NudgeNotAllowed,
  StravaNotAllowed,
}

public class ChallengeException(ChallengeError error, string? message = null) : Exception(message ?? error switch
{
  ChallengeError.QuestFull => "This quest already has 20 friends.",
  ChallengeError.InviteExpired => "This link has expired.",
  ChallengeError.JoinClosed => "This quest has ended.",
  ChallengeError.NotHost => "Only the host can do this.",
  ChallengeError.Locked => "The goal and length lock once the quest starts.",
  ChallengeError.HabitLocked => "This habit belongs to a quest. Leave the quest instead.",
  ChallengeError.AlreadyNudged => "Someone already nudged them today.",
  ChallengeError.StravaNotAllowed => "Strava isn't on for you in this quest.",
  _ => "You can't nudge them now.",
})
{
  public ChallengeError Error { get; } = error;

  // NudgeNotAllowed: done, protected, muted, not_open, not_participant or self.
  // StravaNotAllowed: quest (the host didn't allow it), plan (needs Pro), no_habit.
  public string? Reason { get; init; }
}
