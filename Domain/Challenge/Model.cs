using System.Globalization;
using System.Text;
using Domain.Friend;
using Domain.Proof;

namespace Domain.Challenge;

// A friend quest (called a challenge in code): one shared habit and one group streak. It is free and
// unlimited on every plan, and its habits never count toward the personal habit limit.
public record ChallengeRecord
{
  // The quest's name and cover picture key, e.g. "Sunday crew" and "walk".
  public required string Name { get; init; }
  public string? Cover { get; init; }

  // What everyone does, e.g. "Walk", with an optional goal: 20 "minutes", 1 "km", 10 "pages", or
  // any custom unit (ChallengeRules.GoalUnits).
  public required string Habit { get; init; }
  public decimal? GoalAmount { get; init; }
  public string? GoalUnit { get; init; }

  // The Strava sport for distance and time goals: run, walk, ride or swim. Null: no sport.
  public string? Activity { get; init; }

  public required string[] DaysOfWeek { get; init; }
  public required int LengthDays { get; init; }

  // Check in is always allowed. Any host may allow Strava; each member's plan decides if they use it.
  public bool AllowNfc { get; init; }
  public bool AllowStrava { get; init; }

  // Off: the host lets each new friend in.
  public bool AutoLetIn { get; init; } = true;

  // Grace days (1 per friend each week, shared). The host may turn them off; locks at the start.
  public bool AllowGrace { get; init; } = true;

  // "Walk 20 min", "Run 1 km", "Read".
  public string Task => GoalAmount is { } a && GoalUnit is { } u
    ? $"{Habit} {a.ToString("0.##", CultureInfo.InvariantCulture)} {u}"
    : Habit;

  public bool IsWorkDay(DateOnly date) =>
    DaysOfWeek.Any(d => string.Equals(d, date.DayOfWeek.ToString(), StringComparison.OrdinalIgnoreCase));
}

public enum ChallengeStatus
{
  Waiting = 0, // created, nobody else joined yet
  Active = 1,
  Ended = 2,
  Cancelled = 3, // the host stopped it before anyone joined
}

// The group streak: only confirmed dates count.
public record ChallengeStreak(int Current, int Best, DateOnly? ConfirmedThrough);

public record ChallengePrincipal
{
  public required Guid Id { get; init; }
  public required string HostUserId { get; init; }
  public required DateTime CreatedAtUtc { get; init; }
  public required ChallengeStatus Status { get; init; }
  public required ChallengeStreak Streak { get; init; }

  // Set when the first friend joins: the host's local date then. Goal and length lock with it.
  public DateOnly? StartDate { get; init; }

  // The quest this one goes again from ("Go again"), and the one that goes again from it.
  public Guid? PreviousId { get; init; }
  public Guid? NextId { get; init; }
  public required ChallengeRecord Record { get; init; }

  public DateOnly? EndDate => StartDate?.AddDays(Record.LengthDays - 1);

  public bool IsScheduledOn(DateOnly date) =>
    StartDate is { } s && date >= s && date <= EndDate && Record.IsWorkDay(date);

  public IEnumerable<DateOnly> ScheduledDates()
  {
    if (StartDate is not { } s) yield break;
    for (var d = s; d <= EndDate; d = d.AddDays(1))
      if (Record.IsWorkDay(d))
        yield return d;
  }
}

public enum ParticipantStatus
{
  Asked = 0, // wants in; the host lets them in (Auto let people in is off)
  Joined = 1,
  Declined = 2, // the host said "Not now"
  Left = 4,
}

public record ChallengeParticipantRecord
{
  public bool Muted { get; init; }

  // Strava consent for this quest: share the done tick (true), check in by hand (false), not asked (null).
  public bool? ShareDone { get; init; }

  // A friend may aim higher; the streak only needs the quest goal.
  public decimal? OwnGoal { get; init; }
}

public record ChallengeParticipantPrincipal
{
  public required Guid ChallengeId { get; init; }
  public required FriendUser User { get; init; }
  public required ParticipantStatus Status { get; init; }
  public Guid? HabitId { get; init; }

  // Locked for the quest when joining.
  public required string Timezone { get; init; }
  public required DateTime JoinedAtUtc { get; init; }

  // The member's first quest date (a practice day: a miss costs nothing), and the date they left.
  public DateOnly? StartsOn { get; init; }
  public DateOnly? LeftOn { get; init; }

  // Who shared the link they joined with.
  public string? InvitedByUserId { get; init; }
  public required ChallengeParticipantRecord Record { get; init; }

  public bool Taking => Status == ParticipantStatus.Joined && HabitId != null;
}

public record Challenge
{
  public required ChallengePrincipal Principal { get; init; }
  public required FriendUser Host { get; init; }
  public required List<ChallengeParticipantPrincipal> Participants { get; init; }

  // Members in a stable order: host first, then by join time.
  public List<ChallengeParticipantPrincipal> Members() =>
  [
    .. Participants.Where(p => p.Status == ParticipantStatus.Joined)
      .OrderBy(p => p.User.UserId == Principal.HostUserId ? 0 : 1).ThenBy(p => p.JoinedAtUtc),
  ];

  // No one else can join: the quest has its 20 friends.
  public bool Full() => Members().Count >= ChallengeRules.MaxMembers;
}

// What happened to the group on one confirmed date.
public enum DayResult
{
  EveryoneFinished = 0,
  Held = 1, // nobody counted (first days, rests): no change
  Reset = 2,
  Covered = 3, // grace days covered every miss: the streak still grows
}

public record ChallengeDayPrincipal(Guid ChallengeId, DateOnly Date, DayResult Result, int StreakAfter, int GraceUsed,
  DateTime ConfirmedAtUtc);

// A member's check on one date, as the rules see it. Protected (skip, freeze, vacation) is not done.
public enum MemberDayStatus
{
  Waiting, // the day hasn't opened yet in their timezone
  Open,
  Done,
  Protected,
  Missed,
  NotScheduled,
}

public enum NudgeDelivery
{
  Push,
  Held,
  Inbox,
}

public record ChallengeNudgePrincipal(Guid ChallengeId, string TargetUserId, DateOnly Date, string SenderUserId,
  NudgeDelivery Delivery, DateTime CreatedAtUtc);

// A member's share link: <Quest:LinkBase>{Code}. Every member has their own, for 7 days.
public record ChallengeLinkPrincipal(string Code, Guid ChallengeId, string UserId, DateTime CreatedAtUtc,
  DateTime ExpiresAtUtc);

// A friend asked straight from the invite sheet ("Mia asks you"). One per quest and friend; asking
// again refreshes it. Code is the asker's link, so joining works as through the link, and the ask
// ends with it.
public enum AskStatus
{
  Pending = 0,
  NotNow = 1,
}

public record ChallengeAskRecord(Guid ChallengeId, string FromUserId, string ToUserId, string Code,
  DateTime AskedAtUtc, DateTime ExpiresAtUtc, AskStatus Status);

public record ChallengeAskPrincipal(Guid Id, ChallengeAskRecord Record);

// An ask as the asked friend sees it: the quest and who asked.
public record QuestAsk(ChallengeAskPrincipal Ask, Challenge Challenge, FriendUser From);

public record ChallengeSearch
{
  public required string UserId { get; init; }
  public int Limit { get; init; } = 50;
  public int Skip { get; init; }
}

public static class ChallengeRules
{
  public const int MaxMembers = 20;
  public const int MinLength = 3;
  public const int MaxLength = 365;
  public const int NameMaxLength = 40;

  // A quest's name when the host gives none: its task ("Read 10 pages") when it fits NameMaxLength,
  // else the habit, else the habit cut at a word with "…". Cut between whole characters, so an emoji
  // or an accented letter is never split.
  public static string DefaultName(ChallengeRecord r)
  {
    if (r.Task.Length <= NameMaxLength) return r.Task;
    if (r.Habit.Length <= NameMaxLength) return r.Habit;
    var cut = new StringBuilder();
    var e = StringInfo.GetTextElementEnumerator(r.Habit);
    while (e.MoveNext() && cut.Length + e.GetTextElement().Length <= NameMaxLength - 1) cut.Append(e.GetTextElement());
    var text = cut.ToString();
    var space = text.LastIndexOf(' ');
    return $"{(space > 20 ? text[..space] : text).TrimEnd()}…";
  }
  // A quest habit is a habit like any other: the host types its name. With its goal added it
  // stays within a personal habit's 256-character task.
  public const int HabitMaxLength = 240;
  public const int TaskMaxLength = 256; // the habit with its goal, e.g. "Read 10 pages"
  public const int MaxOwnGoal = 100000;

  // The units the app offers. Any other text up to GoalUnitMaxLength is a custom unit, a count.
  public static readonly string[] GoalUnits = ["times", "minutes", "hours", "pages", "steps", "glasses", "km", "mi", "m"];
  public const int GoalUnitMaxLength = 24;

  // What a goal in this unit needs a proof to measure (ProofMeasures); no goal needs only done.
  public static string MeasureOf(string? unit) => unit switch
  {
    null => ProofMeasures.Done,
    "minutes" or "hours" => ProofMeasures.Time,
    "km" or "mi" or "m" => ProofMeasures.Distance,
    _ => ProofMeasures.Count,
  };
  public static readonly string[] Activities = ["run", "walk", "ride", "swim"];
  public static readonly TimeSpan LinkLifetime = TimeSpan.FromDays(7);
  public const int MaxAsksAtOnce = 50;

  // After this many missed dates in a row a friend rests and stops counting, until they check in.
  public const int RestAfterMisses = 3;

  // Milestones buzz the phone and offer a shared picture.
  public static readonly int[] Milestones = [7, 30, 100];

  // Strava's sport types for each activity (developers.strava.com/docs/reference, read 2026-12-27).
  public static string[] SportTypes(string? activity) => activity switch
  {
    "run" => ["Run", "TrailRun", "VirtualRun"],
    "walk" => ["Walk", "Hike"],
    "ride" => ["Ride", "MountainBikeRide", "GravelRide", "EBikeRide", "EMountainBikeRide", "VirtualRide"],
    "swim" => ["Swim"],
    _ => [],
  };
}
