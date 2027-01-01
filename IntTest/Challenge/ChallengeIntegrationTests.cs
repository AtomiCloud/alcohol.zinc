using System.Text.Json;
using App.Modules.Challenge.API.V1;
using App.Modules.Challenge.Data;
using App.Modules.Check.Data;
using App.Modules.Configurations.Data;
using App.Modules.Device.Data;
using App.Modules.Friend.Data;
using App.Modules.Habit.Data;
using App.Modules.HabitVersion.Data;
using App.Modules.Notification.Data;
using App.Modules.Users.Data;
using App.Modules.Vacation.Data;
using App.StartUp.Database;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Challenge;
using Domain.Check;
using Domain.Device;
using Domain.Entitlement;
using Domain.Exceptions;
using Domain.Habit;
using Domain.Notification;
using Domain.Proof;
using IntTest.Check;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Challenge;

// Friend quests over a real Postgres (PENALTY_TEST_DB), driven through the real check scheduler, so
// streaks, grace days, inbox items and pushes come from real checks.
public class ChallengeIntegrationTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed quest tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(ChallengeIntegrationTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  // Monday 1 March 2027 at noon in Singapore (UTC+8).
  private static readonly DateTime Now = new(2027, 3, 1, 4, 0, 0, DateTimeKind.Utc);
  private static readonly DateOnly Mon = new(2027, 3, 1);
  private const string Sg = "Asia/Singapore";
  private const string La = "America/Los_Angeles";

  private static readonly string[] Daily =
    ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

  // Who is on a plan with Strava (Pro or Ultimate); everyone else is on Free.
  private readonly HashSet<string> _pro = [];
  private readonly FakeProofs _proofs = new();
  private readonly FakePushSender _pushes = new();

  public async Task InitializeAsync()
  {
    if (_conn == null) return;
    _db = PenaltyIntegrationTests.NewContext(_conn);
    _owned = await TestDb.CreateAsync(_conn);
  }

  public async Task DisposeAsync()
  {
    if (_conn == null) return;
    await TestDb.DisposeAsync(_owned, _db);
  }

  private sealed class Plan(HashSet<string> pro) : IEntitlementService
  {
    public Task<Result<Quota>> HabitQuota(string userId) =>
      Task.FromResult<Result<Quota>>(new Quota("free", EntitlementKeys.HabitsMax, 1));
    public Task<Result<bool>> Allows(string userId, string feature) =>
      Task.FromResult<Result<bool>>(feature == "proof.strava" && pro.Contains(userId));
    public Task<Result<Quota>> HabitQuotaFor(string tier) => throw new NotImplementedException();
    public Task<Result<Quota>> SkipQuota(string userId) => throw new NotImplementedException();
    public Task<Result<Quota>> VacationWindowQuota(string userId) => throw new NotImplementedException();
    public Task<Result<Quota>> VacationMaxDaysQuota(string userId) => throw new NotImplementedException();
    public Task<Result<int>> GetFreezeCapForUser(string userId, int userMaxStreak) => throw new NotImplementedException();
    public Task<Result<Unit>> EnsureHabitsAllowed(string userId) => throw new NotImplementedException();
    public Task<Result<Unit>> EnsureProofPluginAllowed(string userId, PluginManifest plugin) =>
      throw new NotImplementedException();
  }

  // Records what the quest asks of the proof service (the Strava tick on or off).
  private sealed class FakeProofs : IProofService
  {
    public readonly Dictionary<Guid, (string Plugin, string Settings)> Bound = [];
    public IReadOnlyList<PluginManifest> ListPlugins() => [];

    public Task<Result<ProofBindingPrincipal?>> GetBinding(string userId, Guid habitId) =>
      Task.FromResult<Result<ProofBindingPrincipal?>>(Bound.TryGetValue(habitId, out var b)
        ? new ProofBindingPrincipal
        {
          Id = Guid.NewGuid(), HabitId = habitId,
          Record = new ProofBindingRecord { PluginKey = b.Plugin, PluginVersion = 1, Settings = b.Settings },
        }
        : null);

    public Task<Result<ProofBindingPrincipal>> Bind(string userId, Guid habitId, string pluginKey, string settings)
    {
      Bound[habitId] = (pluginKey, settings);
      return Task.FromResult<Result<ProofBindingPrincipal>>(new ProofBindingPrincipal
      {
        Id = Guid.NewGuid(), HabitId = habitId,
        Record = new ProofBindingRecord { PluginKey = pluginKey, PluginVersion = 1, Settings = settings },
      });
    }

    public Task<Result<Unit?>> Unbind(string userId, Guid habitId) =>
      Task.FromResult<Result<Unit?>>(Bound.Remove(habitId) ? new Unit() : (Unit?)null);
  }

  private sealed class FakePushSender : IPushSender
  {
    public readonly List<(string Token, PushMessage Message, DateTime At)> Sent = [];
    public readonly List<(string Token, string Kind, DateTime At)> Busy = []; // FCM could not take these
    public HashSet<string> BusyTokens { get; } = []; // FCM answers 503 for these
    public DateTime Clock { get; set; }
    public bool Enabled => true;

    // Set: the next send of a PauseKind push stops inside FCM (Paused completes) until Resume completes.
    public TaskCompletionSource? Resume { get; set; }
    public string? PauseKind { get; set; }
    public TaskCompletionSource Paused { get; private set; } = new();

    // Pauses the next PauseKind send until the returned gate completes; awaits Paused for it.
    public TaskCompletionSource PauseNext(string kind)
    {
      (Resume, PauseKind, Paused) = (new TaskCompletionSource(), kind, new TaskCompletionSource());
      return Resume;
    }

    public async Task<Result<PushResult>> Send(string token, PushMessage message)
    {
      TaskCompletionSource? resume = null, paused = null;
      lock (Sent)
        if (Resume is { } r && message.Data["kind"] == PauseKind)
          (resume, paused, Resume) = (r, Paused, null);
      if (resume != null)
      {
        paused!.SetResult();
        await resume.Task;
      }

      lock (Sent)
      {
        if (BusyTokens.Contains(token))
        {
          Busy.Add((token, message.Data["kind"], Clock));
          return PushResult.Retry();
        }

        Sent.Add((token, message, Clock));
        return PushResult.Sent;
      }
    }
  }

  private InboxService Inbox() => new(new InboxRepository(_db, NullLogger<InboxRepository>.Instance));

  private ChallengeService Quests() => QuestsOn(_db);

  // The quest service on its own database connection: a second worker (another pod).
  private ChallengeService QuestsOn(MainDbContext db) => new(
    new ChallengeRepository(db, NullLogger<ChallengeRepository>.Instance),
    new FriendRepository(db, NullLogger<FriendRepository>.Instance), new Plan(_pro), _proofs, Checks.Settle,
    new InboxService(new InboxRepository(db, NullLogger<InboxRepository>.Instance)),
    new DeviceService(new DeviceRepository(db, NullLogger<DeviceRepository>.Instance), _pushes,
      NullLogger<DeviceService>.Instance), NullLogger<ChallengeService>.Instance);

  // The real check service, telling quests about each check-in (as DI wires it).
  private CheckService CheckService() => new(new CheckRepository(_db, NullLogger<CheckRepository>.Instance),
    new VacationRepository(_db, NullLogger<VacationRepository>.Instance),
    Checks.FreezeCap(_db, new Checks.FreezeBase(1000)), new StakeRegistry([]), Checks.Setup(_db), Checks.Settle,
    NullLogger<CheckService>.Instance, [Quests()]);

  private async Task<string> User(string name, string timezone = Sg)
  {
    _db.Users.Add(new UserData { Id = name, Username = name, Email = $"{name}@test.local" });
    _db.Configurations.Add(new ConfigurationData { UserId = name, Timezone = timezone });
    _db.DeviceTokens.Add(new DeviceTokenData { Token = $"token-{name}", UserId = name, Platform = "ios" });
    await _db.SaveChangesAsync();
    return name;
  }

  private static ChallengeRecord Walk(int days = 30, bool strava = false) => new()
  {
    Name = "Sunday crew", Habit = strava ? "Run" : "Walk", GoalAmount = strava ? 1 : 20,
    GoalUnit = strava ? "km" : "min", Activity = strava ? "run" : null, DaysOfWeek = Daily, LengthDays = days,
    AllowStrava = strava,
  };

  private async Task<Guid> Create(string host, ChallengeRecord? record = null, string tz = Sg) =>
    (await Quests().Create(host, record ?? Walk(), tz, null, Now)).Get().Principal.Id;

  private async Task<string> Link(string userId, Guid id, DateTime? at = null) =>
    (await Quests().Link(userId, id, at ?? Now)).Get()!.Code;

  private async Task<JoinOutcome> Join(string userId, string code, string tz = Sg, DateTime? at = null) =>
    (await Quests().Join(userId, code, tz, null, at ?? Now)).Get();

  private async Task Report(string userId, Guid habitId, DateTime at) =>
    (await CheckService().Report(userId, habitId, Checks.Manual(at), at)).Get().Should().NotBeNull();

  private async Task Day(DateTime at)
  {
    await CheckService().OpenUpcoming(at);
    await CheckService().CloseDue(at);
    _pushes.Clock = at;
    await Quests().Tick(at);
  }

  // The pushes a phone showed (faces pushes only wake the app).
  private IEnumerable<(string Token, PushMessage Message, DateTime At)> Shown(string token) =>
    _pushes.Sent.Where(p => p.Token == token && !p.Message.DataOnly);

  private async Task<Guid> HabitOf(string userId, Guid questId) =>
    (await _db.ChallengeParticipants.AsNoTracking().SingleAsync(p => p.UserId == userId && p.ChallengeId == questId))
    .HabitId!.Value;

  // Midnight-plus in Singapore on the given March date, as UTC.
  private static DateTime SgAt(int day, int hour, int minute = 0) =>
    new DateTime(2027, 3, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-8);

  [SkippableFact]
  public async Task AQuestWithoutAName_IsCalledAfterItsTask()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    var id = await Create("mia", Walk() with { Name = "  " });
    (await _db.Challenges.AsNoTracking().SingleAsync(c => c.Id == id)).Name.Should().Be("Walk 20 min");
  }

  [SkippableFact]
  public async Task QuestsAreFreeAndUnlimited_AndNeverUseThePersonalHabitLimit()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("sam");

    // Sam is on Free with a 1 habit limit, and joins 6 quests: no cap on hosting or joining.
    for (var i = 0; i < 6; i++)
    {
      var id = await Create("mia");
      (await Join("sam", await Link("mia", id))).Status.Should().Be(ParticipantStatus.Joined);
    }

    var habits = new HabitRepository(_db, NullLogger<HabitRepository>.Instance);
    (await habits.CountHabitsForUser("sam")).Get().Should().Be(0, "quest habits never count toward HabitsMax");
    var personal = await habits.Create("sam", new HabitVersionRecord
    {
      CharityId = null, Task = "Read", DaysOfWeek = Daily,
      Stake = new NodaMoney.Money(0m, NodaMoney.Currency.FromCode("USD")), Ratio = 1m,
      Timezone = Sg,
    }, null, new Quota("free", EntitlementKeys.HabitsMax, 1));
    personal.IsSuccess().Should().BeTrue("6 quests leave room for the 1 personal habit Free allows");
    (await Quests().List("sam", Now)).Get().Should().HaveCount(6);
  }

  [SkippableFact]
  public async Task AQuestHabit_IsAnyHabitTheHostTypes_WithNoGoalOrActivity()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("sam");

    // Longer than the old 40-character limit, with the amount in the name like a personal habit.
    var name = "Practise the piano for 20 minutes before dinner, scales first";
    var custom = Walk() with
    {
      Habit = name, Cover = "music", GoalAmount = null, GoalUnit = null, Activity = null, AllowNfc = true,
    };
    var id = await Create("mia", custom);
    await Join("sam", await Link("mia", id));

    var habitId = await HabitOf("sam", id);
    var habit = await _db.Habits.AsNoTracking().SingleAsync(h => h.Id == habitId);
    habit.PictureKey.Should().Be("music");
    (await _db.HabitVersions.AsNoTracking().Where(v => v.HabitId == habit.Id).Select(v => v.Task).SingleAsync())
      .Should().Be(name, "no goal is added to a name the host typed");

    var tooLong = await Quests().Create("mia", custom with { Habit = new string('a', 241) }, Sg, null, Now);
    tooLong.IsFailure().Should().BeTrue("240 characters plus a goal must fit a habit's 256");
    var stravaWithoutSport = await Quests().Create("mia", custom with { AllowStrava = true }, Sg, null, Now);
    stravaWithoutSport.IsFailure().Should().BeTrue("Strava still needs an activity to know which runs count");
  }

  [SkippableFact]
  public async Task AQuestStartsWhenTheFirstFriendJoins_AnyoneJoinsAnyDay_UpToTwenty()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("sam");
    await User("jo", La);
    var id = await Create("mia");

    // Only Mia so far: waiting, no habit, nothing to check in.
    var waiting = (await Quests().View("mia", id, Now)).Get()!;
    (waiting.Challenge.Principal.Status, waiting.Me.HabitId, waiting.DayNumber).Should()
      .Be((ChallengeStatus.Waiting, (Guid?)null, (int?)null));
    (await _db.Habits.CountAsync(h => h.ChallengeId == id)).Should().Be(0);

    // The host can still change the goal before the start.
    (await Quests().Update("mia", id, Walk(days: 14))).Get()!.Principal.Record.LengthDays.Should().Be(14);

    // Sam joins on Monday afternoon: it starts on Mia's today, and both get a habit from today.
    var samJoin = await Join("sam", await Link("mia", id), at: Now.AddHours(2));
    samJoin.Started.Should().BeTrue();
    var started = (await Quests().View("mia", id, Now.AddHours(2))).Get()!;
    (started.Challenge.Principal.Status, started.Challenge.Principal.StartDate, started.DayNumber)
      .Should().Be((ChallengeStatus.Active, Mon, 1));
    (await _db.Habits.AsNoTracking().Where(h => h.ChallengeId == id).Select(h => h.StartsOn).ToListAsync())
      .Should().Equal(Mon, Mon);
    (await Join("sam", await Link("mia", id), at: Now.AddHours(3))).HabitId.Should().Be(samJoin.HabitId,
      "joining twice creates no second habit");

    // Goal and length are locked now; the name is not.
    (await Quests().Update("mia", id, Walk(days: 30))).FailureOrDefault().Should().BeOfType<ChallengeException>()
      .Which.Error.Should().Be(ChallengeError.Locked);
    (await Quests().Update("mia", id, Walk(days: 14) with { Name = "Lunch walkers" })).Get()!
      .Principal.Record.Name.Should().Be("Lunch walkers");

    // Any member can share: Jo joins on day 10 through Sam's link, and starts on their own today.
    var day10 = SgAt(10, 12);
    var samCode = await Link("sam", id, day10);
    var open = (await Quests().PreviewLink(samCode, day10)).Get()!;
    (open.InviterUsername, open.Full).Should().Be(("sam", false));
    (await Join("jo", samCode, La, day10)).Status.Should().Be(ParticipantStatus.Joined);
    var jo = await _db.ChallengeParticipants.AsNoTracking().SingleAsync(p => p.UserId == "jo");
    (jo.StartsOn, jo.InvitedByUserId).Should().Be((new DateOnly(2027, 3, 9), "sam"));

    // Up to 20 friends.
    for (var i = 4; i <= 20; i++) await Join(await User($"friend{i}"), samCode, Sg, day10);
    (await _db.ChallengeParticipants.CountAsync(p => p.ChallengeId == id && p.Status == (int)ParticipantStatus.Joined))
      .Should().Be(20);
    (await Quests().PreviewLink(samCode, day10)).Get()!.Full.Should().BeTrue("the web page offers to start your own");
    (await Quests().Join(await User("friend21"), samCode, Sg, null, day10)).FailureOrDefault()
      .Should().BeOfType<ChallengeException>().Which.Error.Should().Be(ChallengeError.QuestFull);

    // A link says it has expired only once it has (7 days).
    (await Quests().PreviewLink(samCode, day10.AddDays(7).AddMinutes(-1))).Get().Should().NotBeNull();
    (await Quests().PreviewLink(samCode, day10.AddDays(7))).FailureOrDefault().Should()
      .BeOfType<ChallengeException>().Which.Error.Should().Be(ChallengeError.InviteExpired);
    (await Quests().PreviewLink("nosuchcode", day10)).Get().Should().BeNull();
  }

  [SkippableFact]
  public async Task SharedGraceDays_LetTheGroupStreakGrow_AndNeverSayWhoMissed()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("sam");
    await User("jo");
    var id = await Create("mia");
    var code = await Link("mia", id);
    await Join("sam", code);
    await Join("jo", code);
    var (mia, sam, jo) = (await HabitOf("mia", id), await HabitOf("sam", id), await HabitOf("jo", id));

    // Monday (everyone's first day): all walk. Tuesday: Jo forgets. Wednesday: Sam and Jo forget.
    await Day(Now);
    foreach (var (u, h) in new[] { ("mia", mia), ("sam", sam), ("jo", jo) }) await Report(u, h, SgAt(1, 18));
    await Day(SgAt(2, 1));
    foreach (var (u, h) in new[] { ("mia", mia), ("sam", sam) }) await Report(u, h, SgAt(2, 18));
    await Day(SgAt(3, 1));
    await Report("mia", mia, SgAt(3, 18));
    await Day(SgAt(4, 3));

    // 3 friends share 3 grace days this week: Tuesday takes 1, Wednesday 2, and the streak grows.
    var days = await _db.ChallengeDays.AsNoTracking().OrderBy(d => d.Date).ToListAsync();
    days.Select(d => ((DayResult)d.Result, d.StreakAfter, d.GraceUsed)).Should().Equal(
      (DayResult.EveryoneFinished, 1, 0), (DayResult.Covered, 2, 1), (DayResult.Covered, 3, 2));
    var view = (await Quests().View("sam", id, SgAt(4, 9))).Get()!;
    (view.Challenge.Principal.Streak.Current, view.Grace).Should().Be((3, new GraceWeek(0, 3)));

    // Thursday: Jo forgets again with no grace day left: the streak starts again.
    foreach (var (u, h) in new[] { ("mia", mia), ("sam", sam) }) await Report(u, h, SgAt(4, 18));
    await Day(SgAt(5, 3));
    var c = await _db.Challenges.AsNoTracking().SingleAsync(x => x.Id == id);
    (c.CurrentStreak, c.BestStreak).Should().Be((0, 3));

    // Friends see Done or Not yet, and the inbox never names who missed.
    var thursday = (await Quests().View("mia", id, SgAt(4, 20))).Get()!.Today!;
    thursday.Members.Single(m => m.User.UserId == "jo").Status.Should().Be("not_yet");
    var texts = await _db.InboxNotifications.AsNoTracking().Where(n => n.Kind == InboxKinds.ChallengeDay)
      .Select(n => n.Title + " " + n.Body).ToListAsync();
    texts.Should().NotBeEmpty().And.NotContain(t => t.Contains("miss", StringComparison.OrdinalIgnoreCase));
    texts.Should().Contain("Streak starts again Sunday crew");
  }

  [SkippableFact]
  public async Task WithGraceDaysOff_AMissStartsTheStreakAgain_AndTheSwitchLocksAtTheStart()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("sam");
    var id = await Create("mia", Walk() with { AllowGrace = false });
    (await Quests().Update("mia", id, Walk())).Get()!.Principal.Record.AllowGrace.Should().BeTrue();
    (await Quests().Update("mia", id, Walk() with { AllowGrace = false })).Get().Should().NotBeNull();
    await Join("sam", await Link("mia", id));
    (await Quests().Update("mia", id, Walk())).FailureOrDefault().Should().BeOfType<ChallengeException>()
      .Which.Error.Should().Be(ChallengeError.Locked);
    var (mia, sam) = (await HabitOf("mia", id), await HabitOf("sam", id));

    // Monday: both walk. Tuesday: Sam forgets, and with no grace days the streak starts again.
    await Day(Now);
    await Report("mia", mia, SgAt(1, 18));
    await Report("sam", sam, SgAt(1, 18));
    await Day(SgAt(2, 1));
    await Report("mia", mia, SgAt(2, 18));
    await Day(SgAt(3, 3));
    (await _db.ChallengeDays.AsNoTracking().OrderBy(d => d.Date).Select(d => d.StreakAfter).ToListAsync())
      .Should().Equal(1, 0);
    (await Quests().View("mia", id, SgAt(3, 9))).Get()!.Grace.Should().Be(new GraceWeek(0, 0));
  }

  [SkippableFact]
  public async Task ARestingFriend_StopsCounting_AfterThreeMisses()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("jo");
    var id = await Create("mia");
    await Join("jo", await Link("mia", id));
    var mia = await HabitOf("mia", id);

    // Jo walks on Monday, then is away. Tue and Wed take the 2 grace days, Thu resets, and from
    // Friday Jo rests: Mia alone grows the streak again.
    await Day(Now);
    await Report("mia", mia, SgAt(1, 18));
    await Report("jo", await HabitOf("jo", id), SgAt(1, 19));
    for (var d = 2; d <= 6; d++)
    {
      await Day(SgAt(d, 1));
      await Report("mia", mia, SgAt(d, 18));
    }

    await Day(SgAt(7, 3));
    var days = await _db.ChallengeDays.AsNoTracking().OrderBy(d => d.Date).Select(d => d.StreakAfter).ToListAsync();
    days.Should().Equal(1, 2, 3, 0, 1, 2);
    (await Quests().View("mia", id, SgAt(7, 9))).Get()!.Today!.Members.Single(m => m.User.UserId == "jo").Status
      .Should().Be("resting");
  }

  [SkippableFact]
  public async Task Pushes_TwoWorkersAtOnce_SendEachPushOnce_AndNeverPastThreeBuzzes()
  {
    Skip.If(_conn == null, SkipReason);
    foreach (var u in new[] { "mia", "ana" }) await User(u);
    var id = await Create("mia");
    await Join("ana", await Link("mia", id));
    await Day(SgAt(2, 0, 5));
    var now = SgAt(2, 14);
    // Ana had 2 buzzes today; 2 more pushes that buzz are due now.
    foreach (var at in new[] { SgAt(2, 9), SgAt(2, 11, 30) })
      _db.QuestPushes.Add(new QuestPushData
      {
        UserId = "ana", Kind = QuestPushKinds.Ended, ChallengeId = id, Timezone = Sg, DedupeKey = $"earlier:{at:O}",
        NotBeforeUtc = at, Status = (int)QuestPushStatus.Sent, Buzzed = true, SentAtUtc = at,
      });
    await _db.SaveChangesAsync();
    var repo = new ChallengeRepository(_db, NullLogger<ChallengeRepository>.Instance);
    foreach (var key in new[] { "a", "b" })
      (await repo.EnqueuePush(new QuestPushRecord
      {
        UserId = "ana", Kind = QuestPushKinds.EndsSoon, ChallengeId = id, Timezone = Sg, DedupeKey = $"due:{key}",
        NotBeforeUtc = now,
      })).Get().Should().NotBeNull();
    _pushes.Sent.Clear();
    _pushes.Clock = now;

    // Worker A takes the due pushes and stops inside FCM with the first one: the day's 3rd buzz.
    var gate = _pushes.PauseNext("quest_ends_soon");
    await using var dbA = PenaltyIntegrationTests.NewContext(_conn!);
    var workerA = QuestsOn(dbA).Tick(now);
    await _pushes.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));

    // Meanwhile worker B ticks (another pod) and Mia nudges Ana. B must not send A's pushes again,
    // and the nudge must see A's buzz: it arrives silently.
    await using var dbB = PenaltyIntegrationTests.NewContext(_conn!);
    (await QuestsOn(dbB).Tick(now)).IsSuccess().Should().BeTrue();
    _pushes.Sent.Should().NotContain(p => p.Message.Data["kind"] == "quest_ends_soon", "worker A holds both");
    (await QuestsOn(dbB).Nudge("mia", id, "ana", now)).Get().Should().Be(NudgeDelivery.Inbox);

    gate.SetResult();
    (await workerA.WaitAsync(TimeSpan.FromSeconds(30))).IsSuccess().Should().BeTrue();

    var ana = _pushes.Sent.Where(p => p.Token == "token-ana").Select(p => p.Message).ToList();
    ana.Select(m => m.Data["kind"]).Should().BeEquivalentTo(["quest_ends_soon", "quest_ends_soon", "quest_nudge"],
      "each push once");
    ana.Count(m => !m.Silent).Should().Be(1, "only the 3rd buzz of the day sounds");
    (await _db.QuestPushes.AsNoTracking().CountAsync(p => p.UserId == "ana" && p.Buzzed)).Should().Be(3);
  }

  [SkippableFact]
  public async Task Pushes_LeaseTakenOver_TheFirstWorkerSendsNothingMore()
  {
    Skip.If(_conn == null, SkipReason);
    foreach (var u in new[] { "mia", "ana" }) await User(u);
    var id = await Create("mia");
    await Join("ana", await Link("mia", id));
    await Day(SgAt(2, 0, 5));
    var now = SgAt(2, 14);
    // Ana had her 3 buzzes today, so both due pushes go out at once, silently: "first", then "second".
    foreach (var at in new[] { SgAt(2, 8), SgAt(2, 10), SgAt(2, 12) })
      _db.QuestPushes.Add(new QuestPushData
      {
        UserId = "ana", Kind = QuestPushKinds.Ended, ChallengeId = id, Timezone = Sg, DedupeKey = $"earlier:{at:O}",
        NotBeforeUtc = at, Status = (int)QuestPushStatus.Sent, Buzzed = true, SentAtUtc = at,
      });
    await _db.SaveChangesAsync();
    var repo = new ChallengeRepository(_db, NullLogger<ChallengeRepository>.Instance);
    foreach (var (key, at) in new[] { ("first", now.AddMinutes(-1)), ("second", now) })
      (await repo.EnqueuePush(new QuestPushRecord
      {
        UserId = "ana", Kind = QuestPushKinds.EndsSoon, ChallengeId = id, Timezone = Sg, DedupeKey = key,
        NotBeforeUtc = at,
      })).Get().Should().NotBeNull();
    _pushes.Sent.Clear();
    _pushes.Clock = now;

    // Worker A claims both and is slow inside FCM with the first, so its claim on the second runs out.
    var gateA = _pushes.PauseNext("quest_ends_soon");
    await using var dbA = PenaltyIntegrationTests.NewContext(_conn!);
    var workerA = QuestsOn(dbA).Tick(now);
    await _pushes.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
    await _db.QuestPushes.Where(p => p.DedupeKey == "second")
      .ExecuteUpdateAsync(s => s.SetProperty(p => p.ClaimedUntilUtc, now.AddMinutes(-1)));

    // Worker B (another pod) takes the second over and is inside FCM with it when A gets FCM's answer.
    // A must leave the second to B.
    var gateB = _pushes.PauseNext("quest_ends_soon");
    await using var dbB = PenaltyIntegrationTests.NewContext(_conn!);
    var workerB = QuestsOn(dbB).Tick(now);
    await _pushes.Paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
    gateA.SetResult();
    (await workerA.WaitAsync(TimeSpan.FromSeconds(30))).IsSuccess().Should().BeTrue();
    gateB.SetResult();
    (await workerB.WaitAsync(TimeSpan.FromSeconds(30))).IsSuccess().Should().BeTrue();

    _pushes.Sent.Count(p => p.Token == "token-ana").Should().Be(2, "each push once");
    (await _db.QuestPushes.AsNoTracking().Where(p => p.DedupeKey == "first" || p.DedupeKey == "second")
        .Select(p => p.Status).ToListAsync())
      .Should().Equal((int)QuestPushStatus.Sent, (int)QuestPushStatus.Sent);
  }

  [SkippableFact]
  public async Task Pushes_DecidedAtTheSameTime_TheSecondWaitsForTheFirstsBuzz()
  {
    Skip.If(_conn == null, SkipReason);
    foreach (var u in new[] { "mia", "ana" }) await User(u);
    var id = await Create("mia");
    await Join("ana", await Link("mia", id));
    var now = SgAt(2, 14);
    var since = now.AddHours(-26);
    // Ana had 2 buzzes today: only one more may sound.
    foreach (var at in new[] { SgAt(2, 9), SgAt(2, 11, 30) })
      _db.QuestPushes.Add(new QuestPushData
      {
        UserId = "ana", Kind = QuestPushKinds.Ended, ChallengeId = id, Timezone = Sg, DedupeKey = $"earlier:{at:O}",
        NotBeforeUtc = at, Status = (int)QuestPushStatus.Sent, Buzzed = true, SentAtUtc = at,
      });
    await _db.SaveChangesAsync();
    await using var dbA = PenaltyIntegrationTests.NewContext(_conn!);
    await using var dbB = PenaltyIntegrationTests.NewContext(_conn!);
    var repoA = new ChallengeRepository(dbA, NullLogger<ChallengeRepository>.Instance);
    var repoB = new ChallengeRepository(dbB, NullLogger<ChallengeRepository>.Instance);
    var pushA = (await repoA.EnqueuePush(Due("a"), now)).Get()!;
    var pushB = (await repoB.EnqueuePush(Due("b"), now)).Get()!;
    var tz = CheckWindow.Resolve(Sg);

    // A is still deciding when B starts: B must wait for A's choice, then see its buzz.
    var inside = new TaskCompletionSource();
    var gate = new TaskCompletionSource();
    var decideA = Task.Run(() => repoA.DecidePush(pushA, now, since, buzzes =>
    {
      inside.SetResult();
      gate.Task.Wait(TimeSpan.FromSeconds(30));
      return BuzzRules.Decide(now, tz, true, buzzes);
    }));
    await inside.Task.WaitAsync(TimeSpan.FromSeconds(30));
    var decideB = repoB.DecidePush(pushB, now, since, buzzes => BuzzRules.Decide(now, tz, true, buzzes));
    await Task.Delay(500);
    gate.SetResult();

    (await decideA).Get().Should().Be(new PushDecision(true, true, null));
    (await decideB).Get().Should().Be(new PushDecision(true, false, null), "A took the day's last buzz");

    QuestPushRecord Due(string key) => new()
    {
      UserId = "ana", Kind = QuestPushKinds.EndsSoon, ChallengeId = id, Timezone = Sg, DedupeKey = $"due:{key}",
      NotBeforeUtc = now,
    };
  }

  [SkippableFact]
  public async Task Pushes_FcmBusy_TriedAgainLater_ThenGivenUp_WithoutCountingABuzz()
  {
    Skip.If(_conn == null, SkipReason);
    foreach (var u in new[] { "mia", "ana" }) await User(u);
    var id = await Create("mia");
    await Join("ana", await Link("mia", id));
    await Day(SgAt(2, 0, 5));
    _pushes.Sent.Clear();

    // 9:00: FCM is busy for Ana's phone. The nudge waits, and goes again 1 then 2 minutes later.
    _pushes.BusyTokens.Add("token-ana");
    _pushes.Clock = SgAt(2, 9);
    (await Quests().Nudge("mia", id, "ana", SgAt(2, 9))).Get().Should().Be(NudgeDelivery.Held);
    await Day(SgAt(2, 9, 1));
    BusyNudges().Should().Equal(SgAt(2, 9), SgAt(2, 9, 1));
    await Day(SgAt(2, 9, 2));
    BusyNudges().Should().HaveCount(2, "the second retry waits 2 minutes");
    _pushes.BusyTokens.Clear();
    await Day(SgAt(2, 9, 3));
    var (_, message, at) = _pushes.Sent.Should().ContainSingle(p => p.Token == "token-ana").Subject;
    (message.Title, message.Silent, at).Should().Be(("mia nudged you", false, SgAt(2, 9, 3)));
    var sent = await _db.QuestPushes.AsNoTracking().SingleAsync(p => p.Kind == QuestPushKinds.Nudge);
    (sent.Status, sent.Retries, sent.Buzzed).Should().Be(((int)QuestPushStatus.Sent, 2, true));

    // Next day FCM stays busy: after 5 retries the nudge is given up, and no buzz is counted.
    _pushes.BusyTokens.Add("token-ana");
    _pushes.Busy.Clear();
    _pushes.Clock = SgAt(3, 12);
    (await Quests().Nudge("mia", id, "ana", SgAt(3, 12))).Get().Should().Be(NudgeDelivery.Held);
    for (var minute = 1; minute <= 40; minute++) await Day(SgAt(3, 12, minute));
    BusyNudges().Select(at => (at - SgAt(3, 12)).TotalMinutes).Should().Equal(0, 1, 3, 7, 15, 31);
    var given = await _db.QuestPushes.AsNoTracking()
      .SingleAsync(p => p.Kind == QuestPushKinds.Nudge && p.Status != (int)QuestPushStatus.Sent);
    (given.Status, given.Retries, given.Buzzed).Should().Be(((int)QuestPushStatus.Undelivered, 5, false));
    var dayThree = SgAt(3, 0);
    (await _db.QuestPushes.AsNoTracking().AnyAsync(p => p.UserId == "ana" && p.Buzzed && p.SentAtUtc >= dayThree))
      .Should().BeFalse();

    List<DateTime> BusyNudges() =>
      _pushes.Busy.Where(b => b.Token == "token-ana" && b.Kind == "quest_nudge").Select(b => b.At).ToList();
  }

  [SkippableFact]
  public async Task Pushes_NeverBeforeEight_AtMostThreeBuzzesADay_TwoHoursApart()
  {
    Skip.If(_conn == null, SkipReason);
    foreach (var u in new[] { "mia", "sam", "jo", "ana" }) await User(u);
    var id = await Create("mia");
    var code = await Link("mia", id);
    foreach (var u in new[] { "sam", "jo", "ana" }) await Join(u, code);
    var habits = new Dictionary<string, Guid>();
    foreach (var u in new[] { "mia", "sam", "jo", "ana" }) habits[u] = await HabitOf(u, id);
    await Day(SgAt(2, 0, 5));
    _pushes.Sent.Clear();

    // Tuesday 6:30 am: Mia and Sam finish. Ana hears nothing until 8 am, then one push for both.
    await Report("mia", habits["mia"], SgAt(2, 6, 30));
    await Report("sam", habits["sam"], SgAt(2, 6, 40));
    await Day(SgAt(2, 7, 50));
    Shown("token-ana").Should().BeEmpty("nothing before 8 am");
    await Day(SgAt(2, 8));
    var first = Shown("token-ana").Should().ContainSingle().Subject.Message;
    (first.Title, first.Body, first.Silent).Should().Be(("2/4 done", "mia and sam", false));
    first.Data["kind"].Should().Be("quest_finished");

    // 9:00: Mia nudges Ana. Under 2 hours since 8:00, so it waits until 10:00.
    (await Quests().Nudge("mia", id, "ana", SgAt(2, 9))).Get().Should().Be(NudgeDelivery.Held);
    await Day(SgAt(2, 9, 30));
    Shown("token-ana").Count().Should().Be(1);
    await Day(SgAt(2, 10));
    var nudge = Shown("token-ana").Last().Message;
    (nudge.Title, nudge.Body, nudge.Silent).Should().Be(("mia nudged you", "Walk today?", false));
    (await Quests().Nudge("sam", id, "ana", SgAt(2, 10))).FailureOrDefault().Should()
      .BeOfType<ChallengeException>().Which.Error.Should().Be(ChallengeError.AlreadyNudged);

    // 12:30: Jo finishes, so Ana is the last one: a third buzz. 20:30: still open arrives silently.
    await Report("jo", habits["jo"], SgAt(2, 12, 30));
    await Day(SgAt(2, 12, 33));
    var last = Shown("token-ana").Last().Message;
    (last.Title, last.Body, last.Silent).Should().Be(("Sunday crew", "Everyone else is done", false));
    await Day(SgAt(2, 20, 30));
    var evening = Shown("token-ana").Last().Message;
    (evening.Title, evening.Body, evening.Silent).Should().Be(("Sunday crew needs you", "Still open today", true));

    var ana = Shown("token-ana").ToList();
    ana.Count(p => !p.Message.Silent).Should().Be(3);
    ana.Should().OnlyContain(p => ChallengeTexts.Words(p.Message.Title) + ChallengeTexts.Words(p.Message.Body) <= 8);
    // Mia was done first: nobody's finish pushed her.
    Shown("token-mia").Where(p => p.Message.Data["kind"] is "quest_finished" or "quest_last_one")
      .Should().BeEmpty();

    // A muted quest stays in the inbox but never pushes.
    (await Quests().UpdateMe("ana", id, true, null, false, null)).Get().Should().NotBeNull();
    await Day(SgAt(3, 21));
    Shown("token-ana").Where(p => p.At > SgAt(3, 0)).Should().BeEmpty();
  }

  [SkippableFact]
  public async Task Faces_EveryCheckInAndUndo_WakesTheOthersSilently_OncePerTwentyMinutes()
  {
    Skip.If(_conn == null, SkipReason);
    foreach (var u in new[] { "mia", "sam", "ana" }) await User(u);
    var id = await Create("mia");
    var code = await Link("mia", id);
    foreach (var u in new[] { "sam", "ana" }) await Join(u, code);
    // Ana muted the quest: her widget still redraws. She is also in Sam's quest.
    (await Quests().UpdateMe("ana", id, true, null, false, null)).Get().Should().NotBeNull();
    var other = await Create("sam", Walk() with { Name = "Readers", Habit = "Read" });
    await Join("ana", await Link("sam", other));
    var mia = await HabitOf("mia", id);
    await Day(SgAt(2, 0, 5));
    _pushes.Sent.Clear();

    // 6:30 am, before quiet hours end: Mia checks in. Sam and Ana's phones wake within the minute,
    // showing nothing; Mia's doesn't.
    await Report("mia", mia, SgAt(2, 6, 30));
    await Day(SgAt(2, 6, 31));
    Faces("token-sam").Should().Equal(SgAt(2, 6, 31));
    Faces("token-ana").Should().Equal(SgAt(2, 6, 31));
    Faces("token-mia").Should().BeEmpty();
    var (_, face, _) = _pushes.Sent.First(p => p.Token == "token-ana");
    (face.DataOnly, face.Data["kind"], face.Data["challengeId"]).Should().Be((true, "quest_faces", id.ToString()));
    // It carries Ana's day and the faces of both her quests, the changed one first, so her phone
    // redraws without asking zinc: Mia done, nobody else.
    face.Data["at"].Should().Be(SgAt(2, 6, 31).ToString("O"));
    var quests = JsonDocument.Parse(face.Data["quests"]).RootElement.EnumerateArray().ToList();
    quests.Select(q => q.GetProperty("id").GetString()).Should().Equal(id.ToString(), other.ToString());
    quests.Select(q => (q.GetProperty("date").GetString(), q.GetProperty("streak").GetInt32(),
      q.GetProperty("me").GetBoolean())).Should().AllBeEquivalentTo(("2027-03-02", 0, false));
    quests[0].GetProperty("m").EnumerateArray().Select(f => $"{f[0].GetString()}{f[1].GetInt32()}")
      .Should().BeEquivalentTo("M1", "S0", "A0");
    quests[1].GetProperty("m").EnumerateArray().Select(f => $"{f[0].GetString()}{f[1].GetInt32()}")
      .Should().Equal("S0", "A0");

    // 6:35 Mia undoes it: this window's push is spent, so one more goes at 6:40 (the next 20 minute
    // window), after the undo. Sam finishing at 6:36 shares it for Ana, and wakes Mia at once.
    (await CheckService().Undo("mia", mia, null, false, SgAt(2, 6, 35))).IsSuccess().Should().BeTrue();
    await Report("sam", await HabitOf("sam", id), SgAt(2, 6, 36));
    await Day(SgAt(2, 6, 37));
    Faces("token-ana").Should().Equal(SgAt(2, 6, 31));
    Faces("token-mia").Should().Equal(SgAt(2, 6, 37));
    await Day(SgAt(2, 6, 40));
    Faces("token-ana").Should().Equal(SgAt(2, 6, 31), SgAt(2, 6, 40));
    Faces("token-sam").Should().Equal(SgAt(2, 6, 31), SgAt(2, 6, 40));
    // The 6:40 push tells Sam the state after the undo: only Sam is done.
    var late = JsonDocument.Parse(_pushes.Sent.Last(p => p.Token == "token-sam").Message.Data["quests"]).RootElement[0];
    late.GetProperty("me").GetBoolean().Should().BeTrue();
    late.GetProperty("m").EnumerateArray().Select(f => $"{f[0].GetString()}{f[1].GetInt32()}")
      .Should().BeEquivalentTo("M0", "S1", "A0");
    await Day(SgAt(2, 7, 30));
    Faces("token-ana").Should().HaveCount(2, "nothing changed since 6:40");

    // Faces pushes show nothing, so they never count as buzzes, and nothing was shown before 8 am.
    (await _db.QuestPushes.AsNoTracking().AnyAsync(p => p.Kind == QuestPushKinds.Faces && p.Buzzed))
      .Should().BeFalse();
    _pushes.Sent.Where(p => !p.Message.DataOnly).Should().BeEmpty();

    List<DateTime> Faces(string token) => _pushes.Sent
      .Where(p => p.Token == token && p.Message.Data["kind"] == "quest_faces").Select(p => p.At).ToList();
  }

  [SkippableFact]
  public async Task StravaConsent_IsPerQuest_AndFriendsOnlyEverSeeDone()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia"); // Free host
    await User("sam");
    await User("jo");
    _pro.Add("sam");

    // A Free host may allow Strava: Run 1 km.
    var id = await Create("mia", Walk(strava: true));
    var code = await Link("mia", id);
    await Join("sam", code);
    await Join("jo", code);
    var samHabit = await HabitOf("sam", id);

    // Sam (Pro) shares the done tick: Strava proves the habit only for a run of 1 km or more.
    (await Quests().UpdateMe("sam", id, null, null, false, true)).Get().Should().NotBeNull();
    var (plugin, settings) = _proofs.Bound[samHabit];
    plugin.Should().Be("strava");
    var parsed = JsonDocument.Parse(settings).RootElement;
    parsed.GetProperty("minDistanceM").GetDouble().Should().Be(1000);
    parsed.GetProperty("sportTypes").EnumerateArray().Select(e => e.GetString()).Should().Contain("Run");

    // Jo (Free) checks in by hand: Strava is refused for the plan, not the quest.
    (await Quests().UpdateMe("jo", id, null, null, false, true)).FailureOrDefault().Should()
      .BeOfType<ChallengeException>().Which.Reason.Should().Be("plan");

    // What Mia's app gets about Sam: Done or Not yet, never Strava, distance or Sam's consent.
    await Day(Now);
    var forMia = (await Quests().View("mia", id, Now)).Get()!.ToRes();
    var aboutFriends = JsonSerializer.Serialize(forMia.Today!.Members) + JsonSerializer.Serialize(forMia.Members);
    aboutFriends.Should().NotContainAny("Strava", "Distance", "ShareDone", "Pace");
    forMia.Today.Members.Select(m => m.Status).Should().OnlyContain(st => st == "done" || st == "not_yet");
    forMia.Me.ShareDone.Should().BeNull("Mia's own consent; Sam's is never sent to her");

    // Sam changes their mind in quest settings: back to check in, from the next run.
    (await Quests().UpdateMe("sam", id, null, null, false, false)).Get().Should().NotBeNull();
    _proofs.Bound.Should().NotContainKey(samHabit);
    (await _db.ChallengeParticipants.AsNoTracking().SingleAsync(p => p.UserId == "sam")).ShareDone.Should().BeFalse();

    // A quest without Strava refuses the tick for everyone.
    var plain = await Create("mia");
    await Join("sam", await Link("mia", plain));
    (await Quests().UpdateMe("sam", plain, null, null, false, true)).FailureOrDefault().Should()
      .BeOfType<ChallengeException>().Which.Reason.Should().Be("quest");
  }

  [SkippableFact]
  public async Task AQuestGoal_TakesAnyUnit_UpToAHundredThousand()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    Task<Result<Domain.Challenge.Challenge>> Make(decimal amount, string unit) =>
      Quests().Create("mia", Walk() with { Habit = "Swim", GoalAmount = amount, GoalUnit = unit }, Sg, null, Now);

    // A custom unit is the host's own words; a listed one keeps the list's spelling.
    (await Make(40, " laps of the pool ")).Get().Principal.Record.Task.Should().Be("Swim 40 laps of the pool");
    (await Make(10, "Pages")).Get().Principal.Record.GoalUnit.Should().Be("pages");
    (await Make(20, "min")).Get().Principal.Record.GoalUnit.Should().Be("minutes", "older builds still send min");
    (await Make(100000, "steps")).Get().Principal.Record.Task.Should().Be("Swim 100000 steps");

    (await Make(100001, "steps")).IsFailure().Should().BeTrue("goals stop at 100000");
    (await Make(5, new string('x', 25))).IsFailure().Should().BeTrue("a unit is at most 24 characters");
    var tooLong = await Quests().Create("mia",
      Walk() with { Habit = new string('a', 240), GoalAmount = 100000, GoalUnit = new string('u', 24) }, Sg, null, Now);
    tooLong.IsFailure().Should().BeTrue("the habit with its goal must fit a habit's 256 characters");
  }

  [SkippableFact]
  public async Task Strava_OnlyChecksDistanceOrTime_ACountGoalNeverCompletesFromIt()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("sam");
    _pro.Add("sam");

    // A count goal can't use Strava: an activity has no pages.
    var pages = await Quests().Create("mia", Walk(strava: true) with { GoalAmount = 10, GoalUnit = "pages" }, Sg,
      null, Now);
    pages.FailureOrDefault().Should().BeOfType<InvalidRequestException>();

    // A time goal in hours: a run of an hour or more proves it.
    var hours = await Create("mia", Walk(strava: true) with { GoalAmount = 1.5m, GoalUnit = "hours" });
    await Join("sam", await Link("mia", hours));
    (await Quests().UpdateMe("sam", hours, null, null, false, true)).Get().Should().NotBeNull();
    var (_, timed) = _proofs.Bound[await HabitOf("sam", hours)];
    JsonDocument.Parse(timed).RootElement.GetProperty("minMovingTimeS").GetInt32().Should().Be(5400);

    // A quest stored with a count unit (as if written before this rule) still never binds Strava.
    var metres = await Create("mia", Walk(strava: true) with { GoalAmount = 800, GoalUnit = "m" });
    await Join("sam", await Link("mia", metres));
    var row = await _db.Challenges.SingleAsync(c => c.Id == metres);
    row.GoalUnit = "pages";
    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();
    (await Quests().UpdateMe("sam", metres, null, null, false, true)).FailureOrDefault().Should()
      .BeOfType<ChallengeException>().Which.Reason.Should().Be("goal");
    _proofs.Bound.Should().NotContainKey(await HabitOf("sam", metres));
  }

  private async Task Friends(string a, string b)
  {
    _db.Friendships.Add(new FriendshipData { UserId = a, FriendUserId = b });
    _db.Friendships.Add(new FriendshipData { UserId = b, FriendUserId = a });
    await _db.SaveChangesAsync();
  }

  [SkippableFact]
  public async Task AskingFriends_ReachesOnlyFriends_OncePerQuest_AndJoiningOrNotNowEndsIt()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia");
    await User("sam");
    await User("jo");
    await User("lee");
    await Friends("mia", "sam");
    await Friends("mia", "lee");
    var id = await Create("mia");
    _pushes.Clock = Now;

    // Jo is not Mia's friend, so only Sam and Lee are asked.
    (await Quests().AskFriends("mia", id, ["sam", "jo", "lee", "mia"], Now)).Get().Should().Be(2);
    (await Quests().ListAsks("jo", Now)).Get().Should().BeEmpty();
    var samAsk = (await Quests().ListAsks("sam", Now)).Get().Should().ContainSingle().Subject;
    (samAsk.From.Username, samAsk.Ask.Record.Code).Should().Be(("mia", await Link("mia", id)));
    (await _db.InboxNotifications.CountAsync(i => i.UserId == "sam" && i.Kind == InboxKinds.ChallengeAsk)).Should().Be(1);
    await Quests().Tick(Now);
    _pushes.Sent.Where(p => p.Token == "token-sam").Select(p => p.Message.Title).Should().Equal("mia asks you");

    // Asking again an hour later reaches nobody twice.
    (await Quests().AskFriends("mia", id, ["sam"], Now.AddHours(1))).Get().Should().Be(0);
    await Quests().Tick(Now.AddHours(1));
    _pushes.Sent.Count(p => p.Token == "token-sam").Should().Be(1);

    // Sam joins with the ask, as through Mia's link: the quest starts and the ask is gone.
    (await Join("sam", samAsk.Ask.Record.Code)).Started.Should().BeTrue();
    (await Quests().ListAsks("sam", Now)).Get().Should().BeEmpty();

    // Lee says Not now: gone from Lee's list. Only Lee can answer Lee's ask.
    var leeAsk = (await Quests().ListAsks("lee", Now)).Get().Single().Ask.Id;
    (await Quests().NotNowAsk("sam", leeAsk)).Get().Should().BeNull();
    (await Quests().NotNowAsk("lee", leeAsk)).Get().Should().NotBeNull();
    (await Quests().ListAsks("lee", Now)).Get().Should().BeEmpty();

    // Only members ask, and an ask ends with the asker's link.
    (await Quests().AskFriends("jo", id, ["sam"], Now)).Get().Should().BeNull();
    (await Quests().AskFriends("sam", id, ["mia"], Now)).Get().Should().Be(0, "Mia is already in");
    await Friends("sam", "jo");
    (await Quests().AskFriends("sam", id, ["jo"], Now)).Get().Should().Be(1);
    (await Quests().ListAsks("jo", Now.AddDays(7))).Get().Should().BeEmpty();
  }
}
