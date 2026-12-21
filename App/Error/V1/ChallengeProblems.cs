using System.ComponentModel;
using System.Text.Json.Serialization;
using NJsonSchema.Annotations;

namespace App.Error.V1;

// The refusals of circles and challenges (friend quests). Each id is in the API contract.
public abstract class ChallengeProblem(string id, string title, string detail) : IDomainProblem
{
  [JsonIgnore, JsonSchemaIgnore] public string Id { get; } = id;
  [JsonIgnore, JsonSchemaIgnore] public string Title { get; } = title;
  [JsonIgnore, JsonSchemaIgnore] public string Version { get; } = "v1";
  [JsonIgnore, JsonSchemaIgnore] public string Detail { get; } = detail;
}

public class CircleFull() : ChallengeProblem("circle_full", "Circle Full", "This circle already has 10 people.");

public class InviteExpired() : ChallengeProblem("invite_expired", "Invite Expired", "This invite expired.");

public class InviteLinkRevoked()
  : ChallengeProblem("invite_link_revoked", "Invite Link Revoked", "This link is no longer active.");

public class InviteCancelled()
  : ChallengeProblem("invite_cancelled", "Invite Cancelled", "This invite is no longer active.");

public class NotCircleOwner() : ChallengeProblem("not_circle_owner", "Not Circle Owner", "Only the circle owner can do this.");

public class ChallengeSlotsFull() : ChallengeProblem("challenge_slots_full", "Challenge Slots Full",
  "Your challenge slots are full.")
{
  [Description("The user's plan")] public string Tier { get; init; } = string.Empty;
  [Description("Challenge slots in use")] public int Used { get; init; }
  [Description("Challenge slots on the plan")] public int Limit { get; init; }
  [Description("yyyy-MM-dd when the next slot should open, or null")] public string? NextOpensOn { get; init; }
}

public class ChallengeJoinClosed()
  : ChallengeProblem("challenge_join_closed", "Challenge Join Closed", "Joining this challenge has closed.");

public class ChallengeStartTooSoon() : ChallengeProblem("challenge_start_too_soon", "Challenge Start Too Soon",
  "Give everyone at least 48 hours before the start.")
{
  [Description("yyyy-MM-dd: the next date on the chosen days that gives everyone 48 hours")]
  public string? EarliestStartDate { get; init; }
}

public class ChallengeHabitLocked() : ChallengeProblem("challenge_habit_locked", "Challenge Habit Locked",
  "This habit belongs to a challenge. Leave the challenge instead.");

public class AlreadyNudged() : ChallengeProblem("already_nudged", "Already Nudged", "Someone already nudged them today.");

public class NudgeNotAllowed() : ChallengeProblem("nudge_not_allowed", "Nudge Not Allowed", "You can't nudge them now.")
{
  [Description("done, protected, muted, not_open, not_participant or self")]
  public string Reason { get; init; } = string.Empty;
}
