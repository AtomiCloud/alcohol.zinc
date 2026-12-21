using System.Globalization;

namespace Domain.Challenge;

// The words teammates see in Inbox (and later on the phone). No text ever names someone for missing.
public static class ChallengeTexts
{
  // "Mia", "Mia and Sam", "Mia, Sam and 2 others".
  public static string Names(IReadOnlyList<string> names) => names.Count switch
  {
    0 => "",
    1 => names[0],
    2 => $"{names[0]} and {names[1]}",
    _ => $"{names[0]}, {names[1]} and {names.Count - 2} {(names.Count == 3 ? "other" : "others")}",
  };

  // The day item's title: "Mia finished", "Mia and Sam finished", "3 friends finished".
  public static string Finished(IReadOnlyList<string> names) =>
    names.Count <= 2 ? $"{Names(names)} finished" : $"{names.Count} friends finished";

  public const string EveryoneFinished = "Everyone finished";

  public static string Body(string task, string rest) => $"{task} · {rest}";

  public const string StillOpen = "Your check is still open.";
  public const string YouAreDone = "You’re done.";

  public static string Progress(int done, int taking) => $"{done} of {taking} done.";

  public static string NudgeQuestion(string task) =>
    $"Want to {task.ToLower(CultureInfo.InvariantCulture)} today?";

  public static string ShortDate(DateOnly date) => date.ToString("d MMM", CultureInfo.InvariantCulture);

  public static string StreakConfirmed(int finished, DateOnly date) =>
    $"All {finished} finished on {ShortDate(date)}. Every check is final.";

  public static string StreakHeld(int streak) => $"Streak held at {streak} {(streak == 1 ? "day" : "days")}.";

  public static string StreakReset(DateOnly? next, int best) =>
    (next is { } n ? $"We start fresh on {n.DayOfWeek}. " : "") + $"Best streak: {best}.";
}
