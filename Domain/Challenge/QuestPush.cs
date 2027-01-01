using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Domain.Check;

namespace Domain.Challenge;

// What a quest push is about. Each is composed when it is sent, from the quest as it is then, and
// dropped when it no longer applies (e.g. the friend already checked in).
public static class QuestPushKinds
{
  public const string Finished = "finished"; // friends finished; to members still open, several in one
  public const string LastOne = "last_one"; // only the last person still open
  public const string Nudge = "nudge";
  public const string StillOpen = "still_open"; // 8:30 pm, one for all quests
  public const string PlusOne = "plus_one"; // next morning, silent; buzzes at 7, 30 and 100
  public const string EndsSoon = "ends_soon"; // 3 days before the end, once
  public const string WantsIn = "wants_in"; // host only
  public const string Asked = "asked"; // a friend asks you to join, once per quest
  public const string Joined = "joined"; // silent, except the first join that starts the quest
  public const string LetIn = "let_in"; // to the friend the host let in
  public const string SendAgain = "send_again"; // nobody joined in 2 days, to the host, once
  public const string Ended = "ended";
  public const string Faces = "faces"; // shows nothing: a friend checked in or undid it, redraw the widget
}

// Faces pushes wake the app in the background. Apple asks for at most 2 or 3 of those an hour, so a
// person gets at most one per window across all their quests: the first change sends at once, and
// later changes in that window share one more push at the next window's start (the app then reads
// every quest as it is). So each change is followed by a push sent after it.
public static class FacesPush
{
  public static readonly TimeSpan Window = TimeSpan.FromMinutes(20);
  public static readonly TimeSpan Ttl = TimeSpan.FromHours(1);

  public static long WindowOf(DateTime nowUtc) => nowUtc.Ticks / Window.Ticks;

  public static DateTime WindowStart(long window) => new(window * Window.Ticks, DateTimeKind.Utc);

  public static string DedupeKey(string userId, long window) => $"{QuestPushKinds.Faces}:{userId}:{window}";

  // The push carries the faces, so the phone redraws its widget without asking zinc (a login token
  // refreshed in the background could race the app's own). At most this many quests, and at most
  // MaxBytes of them, so the push stays under FCM's and APNs' 4 KB.
  public const int MaxQuests = 10;
  public const int MaxBytes = 2500;

  // Letters as plain UTF-8 ("É" is 2 bytes, not a 6 byte \u00C9).
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  // The quests as JSON, dropping the last ones until it fits MaxBytes.
  public static string Serialize(List<FacesQuest> quests)
  {
    for (var n = quests.Count; n > 0; n--)
    {
      var json = JsonSerializer.Serialize(quests.Take(n), Json);
      if (Encoding.UTF8.GetByteCount(json) <= MaxBytes) return json;
    }

    return "[]";
  }

  // A face's letter, as the app draws it: the first letter or number, upper case.
  public static string Letter(string name)
  {
    foreach (var r in name.EnumerateRunes())
      if (Rune.IsLetter(r) || Rune.IsNumber(r))
        return Rune.ToUpperInvariant(r).ToString();
    return "?";
  }
}

// One quest in a faces push, for the person it goes to: their own day (Date), the group streak,
// whether they are done (Me), and each friend's face, host first: [letter, 1 when done].
public record FacesQuest(string Id, string Date, int Streak, bool Me, List<object[]> M);

public enum QuestPushStatus
{
  Pending = 0,
  Sent = 1,
  Dropped = 2, // no longer applies
  Undelivered = 3, // no phone took it: none registered, or FCM kept failing (QuestPushRetry)
}

// A push FCM could not take now waits and goes again: 1, 2, 4, 8, then 16 minutes later (longer
// when FCM's Retry-After says so), then it is given up as Undelivered.
public static class QuestPushRetry
{
  public const int MaxRetries = 5;
  public static readonly TimeSpan First = TimeSpan.FromMinutes(1);
  public static readonly TimeSpan Longest = TimeSpan.FromHours(1);

  // When to try again after [retries] earlier retries, or null to give up.
  public static DateTime? Next(DateTime nowUtc, int retries, TimeSpan? retryAfter)
  {
    if (retries >= MaxRetries) return null;
    var wait = First * Math.Pow(2, retries);
    if (retryAfter is { } after && after > wait) wait = after;
    return nowUtc + (wait > Longest ? Longest : wait);
  }
}

// One push waiting to go out (or sent). DedupeKey keeps one per subject, e.g. one "finished" per
// member and date. Timezone is the recipient's, for quiet hours and the daily buzz count.
public record QuestPushRecord
{
  public required string UserId { get; init; }
  public required string Kind { get; init; }
  public Guid? ChallengeId { get; init; }
  public DateOnly? Date { get; init; }
  public string? ActorUserId { get; init; }
  public required string Timezone { get; init; }
  public required string DedupeKey { get; init; }
  public required DateTime NotBeforeUtc { get; init; }
}

public record QuestPushPrincipal
{
  public required Guid Id { get; init; }
  public required QuestPushStatus Status { get; init; }
  public DateTime? SentAtUtc { get; init; }
  public bool Buzzed { get; init; }
  public int Retries { get; init; } // times FCM could not take it (QuestPushRetry)
  public Guid? ClaimToken { get; init; } // the claim this worker holds on it, if any
  public required QuestPushRecord Record { get; init; }
}

// Send now (Buzz: with sound) or wait until WaitUntilUtc.
public record PushDecision(bool Send, bool Buzz, DateTime? WaitUntilUtc);

// The calm rules for quest pushes: nothing before 8 am in your own time, at most 3 buzzes a day
// across all quests, 2 hours apart. A push over the 3 still arrives, silently.
public static class BuzzRules
{
  public const int MaxBuzzesPerDay = 3;
  public static readonly TimeSpan MinGap = TimeSpan.FromHours(2);
  public static readonly TimeSpan QuietUntil = TimeSpan.FromHours(8);
  public static readonly TimeSpan StillOpenAt = new(20, 30, 0);

  // recentBuzzesUtc: this person's buzzes over the last day or so; only today's (local) count.
  public static PushDecision Decide(DateTime nowUtc, TimeZoneInfo tz, bool wantsBuzz,
    IReadOnlyCollection<DateTime> recentBuzzesUtc)
  {
    var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
    if (local.TimeOfDay < QuietUntil) return new PushDecision(false, false, NextMorning(nowUtc, tz));
    if (!wantsBuzz) return new PushDecision(true, false, null);

    var today = DateOnly.FromDateTime(local);
    var todays = recentBuzzesUtc
      .Where(b => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(b, tz)) == today).ToList();
    if (todays.Count >= MaxBuzzesPerDay) return new PushDecision(true, false, null);
    var last = recentBuzzesUtc.Count == 0 ? (DateTime?)null : recentBuzzesUtc.Max();
    if (last is { } l && nowUtc - l < MinGap) return new PushDecision(false, false, l + MinGap);
    return new PushDecision(true, true, null);
  }

  // The next 8 am in the zone (today's when it is still before 8 am).
  public static DateTime NextMorning(DateTime nowUtc, TimeZoneInfo tz)
  {
    var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz);
    var day = local.TimeOfDay < QuietUntil ? local.Date : local.Date.AddDays(1);
    return CheckWindow.ToUtc(day + QuietUntil, tz);
  }
}
