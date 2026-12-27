using System.ComponentModel;
using System.Text.Json.Serialization;
using NJsonSchema.Annotations;

namespace App.Error.V1;

// The refusals of friend quests (challenges in code). Each id is in the API contract.
public abstract class ChallengeProblem(string id, string title, string detail) : IDomainProblem
{
  [JsonIgnore, JsonSchemaIgnore] public string Id { get; } = id;
  [JsonIgnore, JsonSchemaIgnore] public string Title { get; } = title;
  [JsonIgnore, JsonSchemaIgnore] public string Version { get; } = "v1";
  [JsonIgnore, JsonSchemaIgnore] public string Detail { get; } = detail;
}

public class QuestFull() : ChallengeProblem("quest_full", "Quest Full", "This quest already has 20 friends.");

public class InviteExpired() : ChallengeProblem("invite_expired", "Invite Expired", "This link has expired.");

public class QuestEnded() : ChallengeProblem("quest_ended", "Quest Ended", "This quest has ended.");

public class NotQuestHost() : ChallengeProblem("not_host", "Not Host", "Only the host can do this.");

public class QuestLocked()
  : ChallengeProblem("quest_locked", "Quest Locked", "The goal and length lock once the quest starts.");

public class ChallengeHabitLocked() : ChallengeProblem("challenge_habit_locked", "Challenge Habit Locked",
  "This habit belongs to a quest. Leave the quest instead.");

public class AlreadyNudged() : ChallengeProblem("already_nudged", "Already Nudged", "Someone already nudged them today.");

public class NudgeNotAllowed() : ChallengeProblem("nudge_not_allowed", "Nudge Not Allowed", "You can't nudge them now.")
{
  [Description("done, protected, muted, not_open, not_participant or self")]
  public string Reason { get; init; } = string.Empty;
}

public class StravaNotAllowed()
  : ChallengeProblem("strava_not_allowed", "Strava Not Allowed", "Strava isn't on for you in this quest.")
{
  [Description("quest (the host didn't allow Strava) or plan (needs Pro or Ultimate)")]
  public string Reason { get; init; } = string.Empty;
}
