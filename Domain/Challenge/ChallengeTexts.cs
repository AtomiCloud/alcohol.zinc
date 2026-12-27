namespace Domain.Challenge;

// The words friends see in Inbox and on the phone. No text ever names someone for missing, and no
// text says Strava, distance, pace or map. Pushes are 8 words or fewer, title and body together.
public static class ChallengeTexts
{
  public const int PushMaxWords = 8;

  // "Mia", "Mia and Sam", "Mia, Sam and 2 others".
  public static string Names(IReadOnlyList<string> names) => names.Count switch
  {
    0 => "",
    1 => names[0],
    2 => $"{names[0]} and {names[1]}",
    _ => $"{names[0]}, {names[1]} and {names.Count - 2} {(names.Count == 3 ? "other" : "others")}",
  };

  public static string Count(int done, int taking) => $"{done}/{taking} done";

  public static string Finished(IReadOnlyList<string> names) => $"{Names(names)} finished";
  public const string EveryoneFinished = "Everyone finished";
  public static string Nudged(string sender) => $"{sender} nudged you";
  public static string NudgeQuestion(string habit) => $"{habit} today?";
  public static string InARow(int streak) => $"{streak} in a row";
  public static string InARowNow(int streak) => $"{streak} in a row now";
  public const string StartsAgain = "Streak starts again";
  public const string EveryoneElseDone = "Everyone else is done";
  public static string NeedsYou(string name) => $"{name} needs you";
  public static string QuestsOpen(int count) => $"{count} quests open now";
  public const string StillOpen = "Still open today";
  public const string ThreeDaysLeft = "3 days left";
  public static string WantsIn(string username) => $"{username} wants in";
  public static string AsksYou(string username) => $"{username} asks you";
  public static string Joined(string username) => $"{username} joined";
  public static string StartsToday(string name) => $"{name} starts today";
  public const string YoureIn = "You’re in";
  public const string SendAgain = "Send the link again?";
  public static string IsWaiting(string name) => $"{name} is waiting";
  public const string DidItTogether = "We did it together";

  public static int Words(string? text) =>
    string.IsNullOrWhiteSpace(text) ? 0 : text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

  // Keeps a push within 8 words: a long quest name drops the body, then shortens the title.
  public static (string Title, string Body) Push(string title, string body)
  {
    if (Words(title) + Words(body) <= PushMaxWords) return (title, body);
    if (Words(title) <= PushMaxWords) return (title, "");
    return (string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(PushMaxWords)), "");
  }
}
