using System.Globalization;
using System.Text.Json;
using CSharp_Result;
using Domain.Check;
using Domain.Device;
using Domain.Habit;
using Domain.Notification;
using Microsoft.Extensions.Logging;

namespace Domain.Strava;

// What matching did to one habit's day. Activity null: the habit lost its activity and is open again.
public record StravaDayChange(SchedulableHabit Habit, DateOnly Date, StravaActivityPrincipal? Activity);

public interface IStravaDoneNotifier
{
  // Best effort, after the change is committed: never fails.
  Task Notify(string userId, TimeZoneInfo tz, List<StravaDayChange> changes, DateTime nowUtc);
}

// Cheers in the Inbox, and on the phone, when Strava completes a habit. One row per habit and day
// (DedupeKey): only a new row pushes, so a swap or a replay just updates its text quietly.
public class StravaDoneNotifier(
  IInboxService inbox,
  IDeviceService devices,
  IHabitRepository habits,
  IStreakService streaks,
  ILogger<StravaDoneNotifier> logger
) : IStravaDoneNotifier
{
  // A phone that stays off longer gets no push; the Inbox still has it.
  public static readonly TimeSpan PushTtl = TimeSpan.FromHours(12);

  // At night (local 22:00 to 08:00) push only for an activity this recent: the user is still up.
  public static readonly TimeSpan NightRecent = TimeSpan.FromHours(3);

  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

  public static string DedupeKey(Guid habitId, DateOnly date) =>
    $"{InboxKinds.StravaDone}:{habitId}:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

  public async Task Notify(string userId, TimeZoneInfo tz, List<StravaDayChange> changes, DateTime nowUtc)
  {
    foreach (var change in changes)
    {
      try
      {
        await NotifyOne(userId, tz, change, nowUtc);
      }
      catch (Exception e)
      {
        logger.LogError(e, "Strava done notice for HabitId={HabitId} of UserId={UserId} threw", change.Habit.HabitId,
          userId);
      }
    }
  }

  private async Task NotifyOne(string userId, TimeZoneInfo tz, StravaDayChange change, DateTime now)
  {
    var version = await habits.GetVersion(change.Habit.VersionId);
    if (version.IsFailure() || version.Get() is not { } v)
    {
      logger.LogWarning("No habit version {VersionId} for a Strava done notice", change.Habit.VersionId);
      return;
    }

    var key = DedupeKey(change.Habit.HabitId, change.Date);
    if (change.Activity is not { } activity)
    {
      // Only an existing cheer changes; a habit nobody cheered stays quiet.
      var (openTitle, openBody) = StravaDoneWords.OpenAgain(v.Record.Task);
      var rewritten = await inbox.Rewrite(userId, new InboxNotificationRecord
      {
        Kind = InboxKinds.StravaDone, Title = openTitle, Body = openBody, DedupeKey = key,
        Data = JsonSerializer.Serialize(new { habitId = change.Habit.HabitId, localDate = change.Date }, Json)
      });
      if (rewritten.IsFailure())
        logger.LogError(rewritten.FailureOrDefault(), "Strava reopen notice failed for UserId={UserId}", userId);
      return;
    }

    var streak = 0;
    var status = await streaks.GetStatusForHabit(userId, change.Habit.HabitId, change.Habit.Timezone,
      change.Habit.DaysOfWeek, now);
    if (status.IsSuccess()) streak = status.Get().CurrentStreak;

    var (title, body) = StravaDoneWords.Done(new StravaDoneFacts(
      HabitId: change.Habit.HabitId,
      Date: change.Date,
      HabitName: v.Record.Task,
      SportType: activity.Record.SportType,
      DistanceM: activity.Record.DistanceM,
      MovingTimeS: activity.Record.MovingTimeS,
      Late: change.Date < CheckWindow.LocalDate(now, tz),
      Streak: streak,
      Staked: v.Record.Stake.Amount > 0));

    var data = new Dictionary<string, string>
    {
      ["kind"] = InboxKinds.StravaDone,
      ["habitId"] = change.Habit.HabitId.ToString(),
      ["localDate"] = change.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
      ["activityId"] = activity.ActivityId.ToString(CultureInfo.InvariantCulture),
      ["sportType"] = activity.Record.SportType,
    };
    var posted = await inbox.Upsert(userId, new InboxNotificationRecord
    {
      Kind = InboxKinds.StravaDone, Title = title, Body = body, DedupeKey = key,
      Data = JsonSerializer.Serialize(new
      {
        habitId = change.Habit.HabitId, localDate = change.Date, activityId = activity.ActivityId,
        sportType = activity.Record.SportType
      }, Json)
    }, bump: false);
    if (posted.IsFailure())
    {
      logger.LogError(posted.FailureOrDefault(), "Strava done notice failed for UserId={UserId}", userId);
      return;
    }

    if (!posted.Get().Created) return;
    if (Quiet(TimeZoneInfo.ConvertTimeFromUtc(now, tz)) && activity.Record.StartUtc < now - NightRecent)
    {
      logger.LogInformation("Strava done push held for the night for UserId={UserId}", userId);
      return;
    }

    var report = await devices.Push(userId, new PushMessage(title, body, data, PushTtl));
    logger.LogInformation("Strava done push for HabitId={HabitId} reached {Phones} phones of UserId={UserId}",
      change.Habit.HabitId, report.Phones, userId);
  }

  private static bool Quiet(DateTime local) => local.Hour >= 22 || local.Hour < 8;
}

public record StravaDoneFacts(
  Guid HabitId,
  DateOnly Date,
  string HabitName,
  string SportType,
  double? DistanceM,
  int? MovingTimeS,
  bool Late,
  int Streak,
  bool Staked);

// The words of the Strava done notice (see the "Strava done notification" spec). Titles stay within
// 45 letters and bodies within 90. An emoji sits after a no-break space, so it never wraps alone.
public static class StravaDoneWords
{
  public const int HabitNameMax = 22;
  private const string Nb = "\u00A0";

  public static (string Title, string Body) Done(StravaDoneFacts f)
  {
    var name = Cut(f.HabitName);
    var did = $"Your {Activity(f.SportType, f.DistanceM, f.MovingTimeS)}";
    // The same habit takes the next everyday message the next day; two habits differ on one day.
    var turn = f.Date.DayNumber + (int)(BitConverter.ToUInt32(f.HabitId.ToByteArray(), 0) % 1000);

    if (f.Late) return ($"{name} is done for yesterday", $"{did} came in late, but it still counted. Good job.");
    if (Milestone(f.Streak))
      return ($"{f.Streak} in a row! {name} done{Nb}🔥", $"{did} made it {f.Streak}. Great job.");
    // A stake shows about 1 day in 3, never the amount: anyone can read a lock screen.
    if (f.Staked && turn % 3 == 0) return ($"Nice work! {name} is done", $"{did} counted, so your stake is safe.");

    return (turn % 5) switch
    {
      0 => ($"Congrats! {name} is done{Nb}🎉", $"{did} on Strava counted. Great job, keep it up."),
      1 => ($"Good job! {name} is done", $"{did} showed up on Strava, so we ticked it off."),
      2 => ($"You did it! {name} is done", $"{did} counted. You said you would, and you did."),
      3 => ($"Nice one! {name} is done{Nb}💪", $"{did} was all you. Strava told us, so it’s ticked off."),
      _ => ($"Wisp: {name} is done{Nb}🦥", $"{did} counted. I had a nap. We both did great."),
    };
  }

  public static (string Title, string Body) OpenAgain(string habitName) =>
    ($"{Cut(habitName)} is open again", "Its Strava activity no longer counts for it.");

  // 3, 7, 14, 30, 50, 100, then every 50.
  public static bool Milestone(int streak) => streak is 3 or 7 or 14 or 30 or 50 || streak >= 100 && streak % 50 == 0;

  // "5.2 km run", else "45 min yoga" or "1 h 20 min ride", else "run". Never the activity's own
  // name: people type private things there.
  public static string Activity(string sportType, double? distanceM, int? movingTimeS)
  {
    var noun = Noun(sportType);
    if (distanceM is { } m && Math.Round(m / 1000, 1) > 0)
      return $"{(m / 1000).ToString("0.#", CultureInfo.InvariantCulture)} km {noun}";
    if (movingTimeS is { } s && s >= 30)
    {
      var minutes = (int)Math.Round(s / 60.0, MidpointRounding.AwayFromZero);
      var time = minutes < 60 ? $"{minutes} min"
        : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
      return $"{time} {noun}";
    }

    return noun;
  }

  private static string Noun(string sportType) => sportType switch
  {
    "Run" or "VirtualRun" => "run",
    "TrailRun" => "trail run",
    "Ride" or "VirtualRide" or "MountainBikeRide" or "GravelRide" or "EBikeRide" or "EMountainBikeRide"
      or "Velomobile" or "Handcycle" => "ride",
    "Walk" => "walk",
    "Hike" => "hike",
    "Swim" => "swim",
    "Yoga" => "yoga",
    "Pilates" => "pilates",
    "Rowing" or "VirtualRow" => "row",
    "WeightTraining" => "weights session",
    "HighIntensityIntervalTraining" => "HIIT",
    "Workout" or "Crossfit" => "workout",
    "" => "activity",
    // Strava's other types read fine as words: "AlpineSki" -> "alpine ski".
    _ => string.Concat(sportType.Select((c, i) => i > 0 && char.IsUpper(c) ? $" {char.ToLowerInvariant(c)}"
      : char.ToLowerInvariant(c).ToString()))
  };

  private static string Cut(string name)
  {
    var n = name.Trim();
    return n.Length <= HabitNameMax ? n : n[..(HabitNameMax - 1)].TrimEnd() + "…";
  }
}
