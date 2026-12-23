using App.Modules.Charities.Data;
using App.Modules.Check.Data;
using App.Modules.Configurations.Data;
using App.Modules.Device.Data;
using App.Modules.Habit.Data;
using App.Modules.HabitVersion.Data;
using App.Modules.Notification.Data;
using App.Modules.Proof.Data;
using App.Modules.Strava.Data;
using App.Modules.System;
using App.Modules.Users.Data;
using App.StartUp.Database;
using App.StartUp.Options;
using CSharp_Result;
using Domain.Device;
using Domain.Habit;
using Domain.Notification;
using Domain.Proof;
using Domain.Strava;
using IntTest.Check;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IntTest.Strava;

// The Strava plugin end to end against a real Postgres (PENALTY_TEST_DB), with Strava's HTTP API
// faked: webhook event -> fetch -> router -> check, plus disconnect and token refresh.
public class StravaIntegrationTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed Strava tests.";
  private static readonly string[] EveryDay =
    ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(StravaIntegrationTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;
  private readonly FakeStravaApi _api = new();
  private readonly FakePushSender _push = new();
  private static readonly Encryptor Encryptor =
    new(Options.Create(new EncryptionOption { Secret = new string('k', 32) }));

  private static readonly DateTime Now = new(2026, 1, 5, 18, 0, 0, DateTimeKind.Utc);
  private static readonly DateTime Morning = new(2026, 1, 5, 7, 0, 0, DateTimeKind.Utc);
  private static readonly DateOnly Monday = new(2026, 1, 5);

  public async Task InitializeAsync()
  {
    if (_conn == null) return;
    _db = PenaltyIntegrationTests.NewContext(_conn);
    _owned = await TestDb.CreateAsync(_conn);
  }

  public async Task DisposeAsync()
  {
    if (_conn == null) return;
    if (_owned != null) await _owned.DisposeAsync();
    await _db.DisposeAsync();
  }

  private StravaConnectionRepository Connections() =>
    new(_db, Encryptor, NullLogger<StravaConnectionRepository>.Instance);

  private StravaActivityRepository Activities() => new(_db, NullLogger<StravaActivityRepository>.Instance);

  private StravaDayService Days() => new(Activities(), new CheckRepository(_db, NullLogger<CheckRepository>.Instance),
    new ProofBindingRepository(_db, NullLogger<ProofBindingRepository>.Instance),
    new ConfigurationRepository(_db, NullLogger<ConfigurationRepository>.Instance), Checks.Settle,
    Checks.Setup(_db), new StravaDoneNotifier(
      new InboxService(new InboxRepository(_db, NullLogger<InboxRepository>.Instance)),
      new DeviceService(new DeviceRepository(_db, NullLogger<DeviceRepository>.Instance), _push,
        NullLogger<DeviceService>.Instance),
      new App.Modules.Habit.Data.HabitRepository(_db, NullLogger<App.Modules.Habit.Data.HabitRepository>.Instance),
      new StreakService(new App.Modules.Habit.Data.StreakRepository(_db,
        NullLogger<App.Modules.Habit.Data.StreakRepository>.Instance)),
      NullLogger<StravaDoneNotifier>.Instance),
    NullLogger<StravaDayService>.Instance);

  private StravaService Service() =>
    new(_api, Connections(), Activities(), Days(), NullLogger<StravaService>.Instance);

  private async Task<string> SeedUser(string? plan = "pro")
  {
    var userId = $"user-{Guid.NewGuid():N}";
    var charityId = Guid.NewGuid();
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    _db.Charities.Add(new CharityData { Id = charityId, Name = $"Charity {charityId:N}" });
    _db.Configurations.Add(new ConfigurationData { UserId = userId, Timezone = "UTC", DefaultCharityId = charityId });
    await _db.SaveChangesAsync();
    // Strava proof is part of Pro and Ultimate; null leaves the user on Free.
    if (plan != null) await Checks.SeedPlan(_db, userId, plan);
    return userId;
  }

  private async Task<Guid> SeedStravaHabit(string userId, string sportTypes = "\"Run\"", int? habitHour = null,
    string task = "Run")
  {
    var habitId = Guid.NewGuid();
    var charityId = Guid.NewGuid();
    _db.Charities.Add(new CharityData { Id = charityId, Name = $"Charity {charityId:N}" });
    _db.Habits.Add(new HabitData { Id = habitId, UserId = userId, Version = 1, Enabled = true });
    _db.HabitVersions.Add(new HabitVersionData
    {
      HabitId = habitId, CharityId = charityId, Version = 1, Task = task, DaysOfWeek = EveryDay,
      NotificationTime = new TimeOnly(19, 0), HabitTime = habitHour is { } h ? new TimeOnly(h, 0) : null,
      Timezone = "UTC",
      StakeCents = 0, StakeCurrency = "USD", RatioBasisPoints = 10000
    });
    _db.ProofBindings.Add(new ProofBindingData
    {
      HabitId = habitId, PluginKey = StravaProofPlugin.Key, PluginVersion = 1,
      Settings = $$"""{"sportTypes":[{{sportTypes}}]}"""
    });
    await _db.SaveChangesAsync();
    return habitId;
  }

  // Connects the user through the service, as the OAuth callback does.
  private async Task Connect(string userId, long athleteId, DateTime? expiresAtUtc = null)
  {
    _api.NextGrant = new StravaGrant(athleteId,
      new StravaTokens($"access-{athleteId}", $"refresh-{athleteId}", expiresAtUtc ?? Now.AddHours(6)));
    (await Service().Connect(userId, "code", "read,activity:read_all")).Get()
      .Should().Be(StravaConnectOutcome.Connected);
  }

  private static StravaWebhookEvent Activity(string aspect, long activityId, long athleteId) => new()
  {
    ObjectType = "activity", AspectType = aspect, ObjectId = activityId, OwnerId = athleteId, EventTimeUtc = Now
  };

  private Task<HabitCheckData?> CheckOn(Guid habitId) =>
    _db.HabitChecks.AsNoTracking().SingleOrDefaultAsync(c => c.HabitId == habitId && c.LocalDate == Monday);

  [SkippableFact]
  public async Task RecordedRun_CompletesTheHabitOnce_WithoutStoringStravaData()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var habitId = await SeedStravaHabit(userId);
    await Connect(userId, athleteId: 1001);
    _api.Activities[555] = new StravaActivity { SportType = "Run", StartDate = Morning };

    (await Service().Process(Activity("create", 555, 1001), Now)).IsSuccess().Should().BeTrue();
    (await Service().Process(Activity("update", 555, 1001), Now)).IsSuccess().Should().BeTrue(); // replay

    (await CheckOn(habitId))!.Status.Should().Be(HabitCheckStatusData.Done);
    (await CheckOn(habitId))!.SettledBy.Should().Be(StravaProofPlugin.Key);
    var evidence = await _db.HabitEvidence.AsNoTracking().SingleAsync(e => e.HabitId == habitId);
    evidence.ExternalId.Should().Be("555");
    evidence.Data.Should().BeNull();
    evidence.OccurredAtUtc.Should().Be(Morning);
    (await _db.HabitExecutions.CountAsync(e => e.HabitVersion!.HabitId == habitId)).Should().Be(1);
    _api.Fetches.Should().Equal([("access-1001", 555L), ("access-1001", 555L)]);
  }

  // On Free the Strava binding is suspended: kept, so an upgrade brings it back, but a run
  // completes nothing. The habit is proven by Check in instead.
  [SkippableFact]
  public async Task FreePlan_StravaBindingIsKeptButSuspended()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser(plan: null);
    var habitId = await SeedStravaHabit(userId);
    await Connect(userId, athleteId: 1002);
    _api.Activities[556] = new StravaActivity { SportType = "Run", StartDate = Morning };

    (await Service().Process(Activity("create", 556, 1002), Now)).IsSuccess().Should().BeTrue();

    (await CheckOn(habitId))?.Status.Should().NotBe(HabitCheckStatusData.Done);
    (await _db.HabitEvidence.CountAsync(e => e.HabitId == habitId)).Should().Be(0);
    (await _db.ProofBindings.CountAsync(b => b.HabitId == habitId)).Should().Be(1);

    // Upgrading needs no resume step: the next activity proves the habit again.
    await Checks.SeedPlan(_db, userId, "pro");
    (await Service().Process(Activity("update", 556, 1002), Now)).IsSuccess().Should().BeTrue();
    (await CheckOn(habitId))!.Status.Should().Be(HabitCheckStatusData.Done);
  }

  [SkippableFact]
  public async Task ManualOrOtherSportActivity_LeavesTheCheckPending_AndUnknownAthleteIsIgnored()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var habitId = await SeedStravaHabit(userId);
    await Connect(userId, athleteId: 1002);
    await Checks.Service(_db).OpenUpcoming(Now);
    _api.Activities[1] = new StravaActivity { SportType = "Run", StartDate = Morning, Manual = true };
    _api.Activities[2] = new StravaActivity { SportType = "Ride", StartDate = Morning };

    await Service().Process(Activity("create", 1, 1002), Now);
    await Service().Process(Activity("create", 2, 1002), Now);
    (await Service().Process(Activity("create", 1, 9999), Now)).IsSuccess().Should().BeTrue();

    (await CheckOn(habitId))!.Status.Should().Be(HabitCheckStatusData.Pending);
    (await _db.HabitEvidence.CountAsync(e => e.HabitId == habitId)).Should().Be(0);
    _api.Fetches.Should().HaveCount(2, "an athlete nobody linked is never fetched");
  }

  [SkippableFact]
  public async Task DeletedActivity_RemovesItsEvidence_ButTheDayStaysDone()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var habitId = await SeedStravaHabit(userId);
    await Connect(userId, athleteId: 1003);
    _api.Activities[777] = new StravaActivity { SportType = "Run", StartDate = Morning };
    await Service().Process(Activity("create", 777, 1003), Now);

    (await Service().Process(Activity("delete", 777, 1003), Now)).IsSuccess().Should().BeTrue();

    (await _db.HabitEvidence.CountAsync(e => e.HabitId == habitId)).Should().Be(0);
    (await CheckOn(habitId))!.Status.Should().Be(HabitCheckStatusData.Done);
  }

  [SkippableFact]
  public async Task ExpiredToken_IsRefreshedOnce_AndStoredEncrypted()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    await SeedStravaHabit(userId);
    await Connect(userId, athleteId: 1004, expiresAtUtc: Now.AddMinutes(2)); // inside the 5-minute margin
    _api.NextRefresh = new StravaTokens("access-new", "refresh-new", Now.AddHours(6));
    _api.Activities[1] = new StravaActivity { SportType = "Run", StartDate = Morning };
    _api.Activities[2] = new StravaActivity { SportType = "Run", StartDate = Morning.AddHours(1) };

    await Service().Process(Activity("create", 1, 1004), Now);
    await Service().Process(Activity("create", 2, 1004), Now);

    _api.Refreshes.Should().Equal("refresh-1004");
    _api.Fetches.Select(f => f.Token).Should().Equal("access-new", "access-new");
    var row = await _db.StravaConnections.AsNoTracking().SingleAsync(c => c.UserId == userId);
    row.RefreshToken.Should().NotContain("refresh-new");
    (await Connections().Get(userId)).Get()!.Record.Tokens.RefreshToken.Should().Be("refresh-new");
  }

  [SkippableFact]
  public async Task RejectedRefresh_OrDeauthorize_PurgesStravaData_ButKeepsDoneDays()
  {
    Skip.If(_conn == null, SkipReason);
    // Deauthorized in Strava's settings after a run counted.
    var alice = await SeedUser();
    var aliceHabit = await SeedStravaHabit(alice);
    await Connect(alice, athleteId: 2001);
    _api.Activities[10] = new StravaActivity { SportType = "Run", StartDate = Morning };
    await Service().Process(Activity("create", 10, 2001), Now);

    await Service().Process(new StravaWebhookEvent
    {
      ObjectType = "athlete", AspectType = "update", ObjectId = 2001, OwnerId = 2001, EventTimeUtc = Now,
      Deauthorized = true
    }, Now);

    // A refresh Strava refuses (revoked elsewhere).
    var bob = await SeedUser();
    var bobHabit = await SeedStravaHabit(bob);
    await Connect(bob, athleteId: 2002, expiresAtUtc: Now.AddMinutes(-1));
    _api.NextRefresh = null;
    _api.Activities[11] = new StravaActivity { SportType = "Run", StartDate = Morning };
    await Service().Process(Activity("create", 11, 2002), Now);

    foreach (var (user, habit) in new[] { (alice, aliceHabit), (bob, bobHabit) })
    {
      (await _db.StravaConnections.AnyAsync(c => c.UserId == user)).Should().BeFalse();
      (await _db.ProofBindings.AnyAsync(b => b.HabitId == habit)).Should().BeFalse();
      (await _db.HabitEvidence.AnyAsync(e => e.HabitId == habit)).Should().BeFalse();
    }
    (await CheckOn(aliceHabit))!.Status.Should().Be(HabitCheckStatusData.Done);
    (await CheckOn(bobHabit)).Should().BeNull("bob's run was never fetched");
  }

  [SkippableFact]
  public async Task Connect_RefusesMissingScopeAndAnAthleteLinkedToSomeoneElse_ThenDisconnectRevokes()
  {
    Skip.If(_conn == null, SkipReason);
    var alice = await SeedUser();
    var mallory = await SeedUser();
    await Connect(alice, athleteId: 3001);

    var noScope = await Service().Connect(mallory, "code", "read,activity:read");
    _api.NextGrant = new StravaGrant(3001, new StravaTokens("a", "mallory-refresh", Now.AddHours(6)));
    var taken = await Service().Connect(mallory, "code", "read,activity:read_all");

    noScope.Get().Should().Be(StravaConnectOutcome.ScopeMissing);
    taken.Get().Should().Be(StravaConnectOutcome.AthleteTaken);
    _api.Revoked.Should().Equal("mallory-refresh");
    (await Connections().GetByAthlete(3001)).Get()!.UserId.Should().Be(alice);

    (await Service().Disconnect(alice)).Get().Should().NotBeNull();
    (await Service().Disconnect(alice)).Get().Should().BeNull();
    _api.Revoked.Should().Equal("mallory-refresh", "refresh-3001");
  }

  private static DateTime At(int day, int hour, int minute = 0) => new(2026, 1, day, hour, minute, 0, DateTimeKind.Utc);

  // Activity id -> the habit it proves, as the read endpoint reports it.
  private async Task<Dictionary<string, Guid?>> DayOf(string userId, DateTime now) =>
    (await Days().ListDay(userId, Monday, now)).Get().ToDictionary(a => a.Principal.ActivityId.ToString(),
      a => a.Principal.Assignment.HabitId);

  private async Task<string?> EvidenceOf(Guid habitId) =>
    (await _db.HabitEvidence.AsNoTracking().SingleOrDefaultAsync(e => e.HabitId == habitId))?.ExternalId;

  private async Task<int> ExecutionsOf(Guid habitId) =>
    await _db.HabitExecutions.CountAsync(e => e.HabitVersion!.HabitId == habitId);

  // Two runs for habits at 09:00 and 18:00. The evening run arrives first and takes the 09:00
  // habit; the morning run then arrives and the day is matched again by start time.
  [SkippableFact]
  public async Task OneActivityProvesOneHabit_AndLateArrivalsAreMatchedByStartTime()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var evening = await SeedStravaHabit(userId, habitHour: 18);
    var morning = await SeedStravaHabit(userId, habitHour: 9);
    await Connect(userId, athleteId: 4001);
    _api.Activities[20] = new StravaActivity { Name = "Evening Run", SportType = "Run", StartDate = At(5, 18, 30) };
    _api.Activities[10] = new StravaActivity { Name = "Morning Run", SportType = "Run", StartDate = At(5, 9, 10) };

    await Service().Process(Activity("create", 20, 4001), At(5, 19));
    (await EvidenceOf(morning)).Should().Be("20", "a single 18:30 run fills the 09:00 habit");
    (await CheckOn(evening))?.Status.Should().NotBe(HabitCheckStatusData.Done);

    await Service().Process(Activity("create", 10, 4001), At(5, 20));

    (await EvidenceOf(morning)).Should().Be("10");
    (await EvidenceOf(evening)).Should().Be("20");
    (await CheckOn(morning))!.Status.Should().Be(HabitCheckStatusData.Done);
    (await CheckOn(evening))!.Status.Should().Be(HabitCheckStatusData.Done);
    (await ExecutionsOf(morning)).Should().Be(1);
    (await ExecutionsOf(evening)).Should().Be(1);
    var day = (await Days().ListDay(userId, Monday, At(5, 20))).Get();
    day.Select(a => (a.Principal.ActivityId, a.Principal.Record.Name, a.Principal.Assignment.HabitId, a.Locked))
      .Should().Equal((10L, "Morning Run", (Guid?)morning, false), (20L, "Evening Run", (Guid?)evening, false));
  }

  // A long run that starts at 23:00 is only sent once it is saved, here 2 hours later.
  [SkippableFact]
  public async Task LongRunArrivingAfterMidnight_StillCountsForItsStartDay_UntilTheUploadWaitEnds()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var habitId = await SeedStravaHabit(userId);
    await Connect(userId, athleteId: 4002, expiresAtUtc: At(6, 12));
    await Checks.Service(_db).OpenUpcoming(At(5, 12));
    _api.Activities[30] = new StravaActivity { SportType = "Run", StartDate = At(5, 23) };

    (await Checks.Service(_db).CloseDue(At(6, 1))).Get().Should().Be(0, "a Strava day waits 2 hours");
    await Service().Process(Activity("create", 30, 4002), At(6, 1));

    (await CheckOn(habitId))!.Status.Should().Be(HabitCheckStatusData.Done);
    (await EvidenceOf(habitId)).Should().Be("30");
  }

  [SkippableFact]
  public async Task ActivityArrivingAfterTheDaySettled_ChangesNothing()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var habitId = await SeedStravaHabit(userId);
    await Connect(userId, athleteId: 4003, expiresAtUtc: At(6, 12));
    await Checks.Service(_db).OpenUpcoming(At(5, 12));
    (await Checks.Service(_db).CloseDue(At(6, 2))).Get().Should().Be(1);
    _api.Activities[40] = new StravaActivity { SportType = "Run", StartDate = At(5, 23) };

    await Service().Process(Activity("create", 40, 4003), At(6, 2, 5));

    (await CheckOn(habitId))!.Status.Should().Be(HabitCheckStatusData.Missed);
    (await EvidenceOf(habitId)).Should().BeNull();
    (await Days().ListDay(userId, Monday, At(6, 2, 5))).Get().Single().Locked.Should().BeTrue();
  }

  // Moving by hand: a swap, "not used" (its habit is open again, cleanly), a pin that the next
  // arrival fills around, and a refusal once the day has settled.
  [SkippableFact]
  public async Task MovingActivities_Swaps_Unassigns_KeepsPins_AndLocksAfterSettle()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var morning = await SeedStravaHabit(userId, habitHour: 9);
    var evening = await SeedStravaHabit(userId, habitHour: 18);
    var ride = await SeedStravaHabit(userId, "\"Ride\"", habitHour: 12);
    await Connect(userId, athleteId: 4004, expiresAtUtc: At(6, 12));
    _api.Activities[10] = new StravaActivity { SportType = "Run", StartDate = At(5, 9, 10) };
    _api.Activities[20] = new StravaActivity { SportType = "Run", StartDate = At(5, 18, 30) };
    var now = At(5, 20);
    await Service().Process(Activity("create", 10, 4004), now);
    await Service().Process(Activity("create", 20, 4004), now);

    // Swap: 10 moves to the evening habit, which held 20.
    var swapped = (await Days().Assign(userId, 10, evening, now)).Get();
    swapped.ToDictionary(a => a.Principal.ActivityId, a => (a.Principal.Assignment.HabitId, a.Principal.Assignment.Pinned))
      .Should().Equal(new Dictionary<long, (Guid?, bool)> { [10] = (evening, true), [20] = (morning, true) });
    (await EvidenceOf(evening)).Should().Be("10");
    (await EvidenceOf(morning)).Should().Be("20");

    // A sport the habit doesn't count is refused.
    (await Days().Assign(userId, 10, ride, now)).IsFailure().Should().BeTrue();

    // Not used: the morning habit is open again, with no execution or event left behind.
    (await Days().Assign(userId, 20, null, now)).IsSuccess().Should().BeTrue();
    (await CheckOn(morning))!.Status.Should().Be(HabitCheckStatusData.Pending);
    (await CheckOn(morning))!.ExecutionId.Should().BeNull();
    (await ExecutionsOf(morning)).Should().Be(0);
    (await EvidenceOf(morning)).Should().BeNull();
    var morningCheck = (await CheckOn(morning))!.Id;
    (await _db.CheckEvents.CountAsync(e => e.CheckId == morningCheck)).Should().Be(0);

    // An update of the unused activity keeps it unused; a new run fills the open habit.
    await Service().Process(Activity("update", 20, 4004), now);
    _api.Activities[30] = new StravaActivity { SportType = "Run", StartDate = At(5, 19) };
    await Service().Process(Activity("create", 30, 4004), now);
    (await DayOf(userId, now)).Should().Equal(new Dictionary<string, Guid?>
    {
      ["10"] = evening, ["20"] = null, ["30"] = morning
    });

    // After the day settles (midnight + 2 h) nothing moves.
    var late = await Days().Assign(userId, 30, null, At(6, 2));
    late.IsFailure().Should().BeTrue();
    late.FailureOrDefault().Should().BeOfType<StravaDayLockedException>();
    (await EvidenceOf(morning)).Should().Be("30");
  }

  private Task<List<InboxNotificationData>> DoneNotices(string userId) =>
    _db.InboxNotifications.AsNoTracking().Where(n => n.UserId == userId && n.Kind == InboxKinds.StravaDone)
      .ToListAsync();

  private async Task SeedPhone(string userId, string token) =>
    (await new DeviceRepository(_db, NullLogger<DeviceRepository>.Instance)
      .Upsert(userId, new DeviceRecord { Token = token, Platform = "ios" }, Now)).IsSuccess().Should().BeTrue();

  // Strava completes the habit: one Inbox row and one push, with the activity's distance and never
  // its name. A replay changes nothing, a dead phone token is dropped, and deleting the activity
  // deletes its notice.
  [SkippableFact]
  public async Task DoneByStrava_CheersOnceInTheInboxAndOnThePhone()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var habitId = await SeedStravaHabit(userId, task: "Morning run");
    await SeedPhone(userId, "live-token");
    await SeedPhone(userId, "dead-token");
    _push.Dead.Add("dead-token");
    await Connect(userId, athleteId: 5005);
    _api.Activities[555] = new StravaActivity
      { Name = "Run past my ex's house", SportType = "Run", StartDate = Morning, Distance = 5210, MovingTime = 1800 };

    await Service().Process(Activity("create", 555, 5005), Now);
    await Service().Process(Activity("update", 555, 5005), Now); // replay

    var notice = (await DoneNotices(userId)).Should().ContainSingle().Subject;
    notice.DedupeKey.Should().Be($"strava_done:{habitId}:2026-01-05");
    notice.Title.Should().Contain("Morning run is done");
    notice.Body.Should().StartWith("Your 5.2 km run").And.NotContain("ex's");
    notice.Data.Should().Contain("\"activityId\":555").And.Contain(habitId.ToString());
    _push.Sent.Select(p => p.Token).Should().Equal("live-token", "dead-token");
    _push.Sent[0].Message.Title.Should().Be(notice.Title);
    _push.Sent[0].Message.Data["kind"].Should().Be("strava_done");
    _push.Sent[0].Message.Ttl.Should().Be(TimeSpan.FromHours(12));
    (await _db.DeviceTokens.AsNoTracking().Where(d => d.UserId == userId).Select(d => d.Token).ToListAsync())
      .Should().Equal("live-token");

    await Service().Process(Activity("delete", 555, 5005), Now);
    (await DoneNotices(userId)).Should().BeEmpty();
  }

  // A habit that loses its activity says so quietly; filling it again rewrites the same row with no
  // second push. Choosing in the app sends nothing. Disconnecting deletes the notices.
  [SkippableFact]
  public async Task LostAndRefilled_UpdatesTheRowQuietly_AndDisconnectDeletesIt()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    await SeedStravaHabit(userId, task: "Morning run", habitHour: 9);
    await SeedPhone(userId, "phone");
    await Connect(userId, athleteId: 6006);
    _api.Activities[10] = new StravaActivity { SportType = "Run", StartDate = Morning, MovingTime = 2700 };
    await Service().Process(Activity("create", 10, 6006), Now);
    _push.Sent.Should().HaveCount(1);

    _api.Activities[10] = new StravaActivity { SportType = "Ride", StartDate = Morning, MovingTime = 2700 };
    await Service().Process(Activity("update", 10, 6006), Now);
    var reopened = (await DoneNotices(userId)).Should().ContainSingle().Subject;
    reopened.Title.Should().Be("Morning run is open again");
    reopened.Data.Should().NotContain("activityId");

    _api.Activities[20] = new StravaActivity { SportType = "Run", StartDate = Morning.AddHours(2), MovingTime = 4800 };
    await Service().Process(Activity("create", 20, 6006), Now);
    var refilled = (await DoneNotices(userId)).Should().ContainSingle().Subject;
    refilled.Body.Should().StartWith("Your 1 h 20 min run");
    refilled.ReadAtUtc.Should().BeNull();
    _push.Sent.Should().HaveCount(1, "one message per habit per day");

    // Picking in the app: nothing new, even for a habit with no notice yet.
    var second = await SeedStravaHabit(userId, task: "Evening run", habitHour: 18);
    (await Days().Assign(userId, 20, second, Now)).IsSuccess().Should().BeTrue();
    (await DoneNotices(userId)).Should().ContainSingle();
    _push.Sent.Should().HaveCount(1);

    (await Service().Disconnect(userId)).IsSuccess().Should().BeTrue();
    (await DoneNotices(userId)).Should().BeEmpty();
  }

  // 10 pm to 8 am the cheer waits in the Inbox unless the activity started in the last 3 hours. An
  // activity that arrives after midnight (before the day settles) is "for yesterday". Notices go
  // with the 7-day clean-up.
  [SkippableFact]
  public async Task NightAndLateSync_AndSevenDayCleanUp()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser();
    var early = await SeedStravaHabit(userId, task: "Morning run", habitHour: 7);
    var late = await SeedStravaHabit(userId, task: "Night swim", sportTypes: "\"Swim\"", habitHour: 23);
    await SeedPhone(userId, "phone");
    await Connect(userId, athleteId: 7007, expiresAtUtc: At(7, 12));
    await Checks.Service(_db).OpenUpcoming(At(5, 12));

    // 23:00: the 07:00 run is too old to wake anyone.
    _api.Activities[1] = new StravaActivity { SportType = "Run", StartDate = Morning, Distance = 5000 };
    await Service().Process(Activity("create", 1, 7007), At(5, 23));
    _push.Sent.Should().BeEmpty();
    (await DoneNotices(userId)).Should().ContainSingle(n => n.DedupeKey!.Contains(early.ToString()));

    // 01:00 the next day: the 23:30 swim counts for yesterday, and it is recent enough to push.
    _api.Activities[2] = new StravaActivity { SportType = "Swim", StartDate = At(5, 23, 30), Distance = 1500 };
    await Service().Process(Activity("create", 2, 7007), At(6, 1));
    var swim = (await DoneNotices(userId)).Single(n => n.DedupeKey!.Contains(late.ToString()));
    swim.Title.Should().Be("Night swim is done for yesterday");
    swim.Body.Should().Be("Your 1.5 km swim came in late, but it still counted. Good job.");
    _push.Sent.Should().ContainSingle().Which.Message.Title.Should().Be(swim.Title);

    (await Activities().DeleteFetchedBefore(DateTime.UtcNow.AddDays(1))).IsSuccess().Should().BeTrue();
    (await DoneNotices(userId)).Should().BeEmpty();
  }

  private sealed class FakePushSender : IPushSender
  {
    public HashSet<string> Dead { get; } = [];
    public List<(string Token, PushMessage Message)> Sent { get; } = [];
    public bool Enabled => true;

    public Task<Result<PushResult>> Send(string token, PushMessage message)
    {
      Sent.Add((token, message));
      return Task.FromResult<Result<PushResult>>(Dead.Contains(token) ? PushResult.Unregistered : PushResult.Sent);
    }
  }

  private sealed class FakeStravaApi : IStravaApi
  {
    public StravaGrant? NextGrant { get; set; }
    public StravaTokens? NextRefresh { get; set; }
    public Dictionary<long, StravaActivity> Activities { get; } = [];
    public List<(string Token, long Id)> Fetches { get; } = [];
    public List<string> Refreshes { get; } = [];
    public List<string> Revoked { get; } = [];

    public Task<Result<StravaGrant>> ExchangeCode(string code) =>
      Task.FromResult<Result<StravaGrant>>(NextGrant ?? throw new InvalidOperationException("no grant set"));

    public Task<Result<StravaTokens?>> Refresh(string refreshToken)
    {
      Refreshes.Add(refreshToken);
      return Task.FromResult<Result<StravaTokens?>>(NextRefresh);
    }

    public Task<Result<StravaActivity?>> GetActivity(string accessToken, long activityId)
    {
      Fetches.Add((accessToken, activityId));
      return Task.FromResult<Result<StravaActivity?>>(Activities.GetValueOrDefault(activityId));
    }

    public Task<Result<Unit>> Revoke(string token)
    {
      Revoked.Add(token);
      return Task.FromResult<Result<Unit>>(new Unit());
    }
  }
}
