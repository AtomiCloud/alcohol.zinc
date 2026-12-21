namespace Domain.Challenge;

// Every expected refusal of the circle and challenge features. The API maps each to its problem.
public enum ChallengeError
{
  CircleFull,
  InviteExpired,
  InviteLinkRevoked,
  InviteCancelled,
  NotCircleOwner,
  SlotsFull,
  JoinClosed,
  StartTooSoon,
  HabitLocked,
  AlreadyNudged,
  NudgeNotAllowed,
}

public class ChallengeException(ChallengeError error, string? message = null) : Exception(message ?? error switch
{
  ChallengeError.CircleFull => "This circle already has 10 people.",
  ChallengeError.InviteExpired => "This invite expired.",
  ChallengeError.InviteLinkRevoked => "This link is no longer active.",
  ChallengeError.InviteCancelled => "This invite is no longer active.",
  ChallengeError.NotCircleOwner => "Only the circle owner can do this.",
  ChallengeError.SlotsFull => "Your challenge slots are full.",
  ChallengeError.JoinClosed => "Joining this challenge has closed.",
  ChallengeError.StartTooSoon => "Give everyone at least 48 hours before the start.",
  ChallengeError.HabitLocked => "This habit belongs to a challenge. Leave the challenge instead.",
  ChallengeError.AlreadyNudged => "Someone already nudged them today.",
  _ => "You can't nudge them now.",
})
{
  public ChallengeError Error { get; } = error;

  // SlotsFull: the user's challenge slots.
  public ChallengeSlots? Slots { get; init; }

  // StartTooSoon: the next valid scheduled date.
  public DateOnly? EarliestStartDate { get; init; }

  // NudgeNotAllowed: done, protected, muted, not_open, not_participant or self.
  public string? Reason { get; init; }
}
