using System.Security.Claims;
using App.Error.V1;
using App.Modules.Charities.Data;
using App.Modules.Check.Data;
using App.Modules.Configurations.API.V1;
using App.Modules.Configurations.Data;
using App.Modules.Entitlement;
using App.Modules.Habit.API.V1;
using App.Modules.Habit.Data;
using App.Modules.HabitVersion.Data;
using App.Modules.NfcTag.Data;
using App.Modules.Proof.Data;
using App.Modules.Protection;
using App.Modules.System;
using App.Modules.Users.Data;
using App.Modules.Vacation.Data;
using App.StartUp.Database;
using App.StartUp.Options;
using App.StartUp.Services.Auth;
using CSharp_Result;
using Domain.Configuration;
using Domain.Habit;
using Domain.Proof;
using Domain.Subscription;
using IntTest.Check;
using IntTest.Penalty;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Validation;

// Bad requests get a 400 ValidationError, not a 500 or a silently stored value. Each test calls
// the real controller action with its real validators and repositories over Postgres
// (PENALTY_TEST_DB); only the plan limits are stubbed.
public class RequestValidationTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed request validation tests.";
  private const string Tz = "Asia/Singapore";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(RequestValidationTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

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

  private async Task<string> SeedUserWithoutConfiguration()
  {
    var userId = $"user-{Guid.NewGuid():N}";
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    await _db.SaveChangesAsync();
    return userId;
  }

  private async Task<(string UserId, Guid CharityId, Guid ConfigId)> SeedUser()
  {
    var userId = $"user-{Guid.NewGuid():N}";
    var charityId = Guid.NewGuid();
    var configId = Guid.NewGuid();
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    _db.Charities.Add(new CharityData { Id = charityId, Name = $"Charity {charityId:N}" });
    _db.Configurations.Add(new ConfigurationData { Id = configId, UserId = userId, Timezone = Tz });
    await _db.SaveChangesAsync();
    return (userId, charityId, configId);
  }

  private static ControllerContext SignedIn(string userId) => new()
  {
    HttpContext = new DefaultHttpContext
    {
      User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, userId)], "test"))
    }
  };

  private HabitController Habits(string userId, bool stakes = true)
  {
    var repo = new HabitRepository(_db, NullLogger<HabitRepository>.Instance);
    var entitlement = new EntitlementService(new AnyPlan(), repo, new FreezePolicy(), null!);
    var router = new ProofRouter(new ProofPluginRegistry([new ManualProofPlugin()]),
      new ProofBindingRepository(_db, NullLogger<ProofBindingRepository>.Instance), Checks.Service(_db),
      Checks.Setup(_db));
    var service = new HabitService(repo, entitlement, Checks.Service(_db), router,
      new NfcTagRepository(_db, NullLogger<NfcTagRepository>.Instance), NullLogger<HabitService>.Instance);
    var options = new StaticOptionsMonitor<HabitOption>(new HabitOption());
    return new HabitController(service, null!, null!, null!, null!, null!,
      new CreateHabitReqValidator(options), new UpdateHabitReqValidator(options), new(), new(), new(), new(),
      stakes ? TestStakes.On : TestStakes.Off)
    {
      ControllerContext = SignedIn(userId)
    };
  }

  private ConfigurationController Configurations(string userId, ClaimRecorder? claims = null)
  {
    var service = new ConfigurationService(
      new ConfigurationRepository(_db, NullLogger<ConfigurationRepository>.Instance), Checks.Service(_db),
      new TransactionManager(NullLogger<TransactionManager>.Instance));
    return new ConfigurationController(service, new(), new(), claims ?? new ClaimRecorder(), null!)
    {
      ControllerContext = SignedIn(userId)
    };
  }

  private static int? Status<T>(ActionResult<T> r) => (r.Result as IStatusCodeActionResult)?.StatusCode;

  // The field names of the ValidationError the controller answered with.
  // ValidationError is internal to App, so its Errors are read by name.
  private static IEnumerable<string> ErrorFields(ControllerBase controller)
  {
    var problem = controller.HttpContext.Items["DomainProblemContext"];
    problem!.GetType().Name.Should().Be("ValidationError");
    return ((IDictionary<string, string[]>)problem.GetType().GetProperty("Errors")!.GetValue(problem)!).Keys;
  }

  private static CreateHabitReq Habit(string[] days, string stake = "0", Guid? charityId = null) =>
    new("Run 5 km", days, "19:00:00", stake, charityId, Tz);

  private Task<List<string[]>> StoredDays(string userId) => _db.HabitVersions.AsNoTracking()
    .Where(v => v.Habit!.UserId == userId).Select(v => v.DaysOfWeek).ToListAsync();

  // ---- GET Habit/{userId}/executions ----

  [SkippableTheory]
  [InlineData("not-a-date", null, null)]
  [InlineData(null, -1, null)]
  [InlineData(null, null, -1)]
  [InlineData(null, int.MaxValue, null)]
  [InlineData(null, 101, null)]
  public async Task Executions_BadQuery_Is400(string? date, int? limit, int? skip)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();

    var res = await Habits(userId).GetDailyExecutions(userId, new SearchHabitExecutionQuery(null, date, limit, skip));

    Status(res).Should().Be(400);
  }

  [SkippableFact]
  public async Task Executions_ValidQuery_Is200()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();

    var res = await Habits(userId).GetDailyExecutions(userId, new SearchHabitExecutionQuery(null, "05-01-2026", 100, 0));

    res.Result.Should().BeOfType<OkObjectResult>();
  }

  // ---- DELETE Habit/{userId}/{habitVersionId}/executions ----

  // A bad date is 400; a day not tapped Done is 409 completion_not_undoable; a settled day is
  // 409 habit_day_locked. Nothing changes.
  [SkippableFact]
  public async Task UndoCompletion_BadDateOrNotUndoable_IsRefused()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();
    var controller = Habits(userId);
    var created = await controller.Create(userId,
      Habit(["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"]));
    var version = created.Result.Should().BeOfType<OkObjectResult>().Subject.Value
      .Should().BeOfType<HabitVersionRes>().Subject;
    HabitCheckData Day(int day, HabitCheckStatusData status, string? by) => new()
    {
      HabitId = version.HabitId, LocalDate = new DateOnly(2026, 1, day), Timezone = Tz,
      OpensAtUtc = new DateTime(2026, 1, day - 1, 16, 0, 0, DateTimeKind.Utc),
      DeadlineUtc = new DateTime(2026, 1, day, 16, 0, 0, DateTimeKind.Utc), Status = status, SettledBy = by
    };
    _db.HabitChecks.AddRange(Day(5, HabitCheckStatusData.Missed, null), Day(6, HabitCheckStatusData.Done, "manual"));
    await _db.SaveChangesAsync();

    Status(await controller.UndoCompletion(userId, version.Id, "05-01-2026")).Should().Be(400);

    var missed = Habits(userId);
    Status(await missed.UndoCompletion(userId, version.Id, "2026-01-05")).Should().Be(409);
    missed.HttpContext.Items["DomainProblemContext"]!.GetType().Name.Should().Be("CompletionNotUndoable");

    var settled = Habits(userId);
    Status(await settled.UndoCompletion(userId, version.Id, "2026-01-06")).Should().Be(409);
    settled.HttpContext.Items["DomainProblemContext"]!.GetType().Name.Should().Be("HabitDayLocked");

    (await _db.HabitChecks.AsNoTracking().Where(c => c.HabitId == version.HabitId).OrderBy(c => c.LocalDate)
        .Select(c => c.Status).ToListAsync())
      .Should().StartWith([HabitCheckStatusData.Missed, HabitCheckStatusData.Done]);
  }

  // Completing a day the user already skipped is still 404 (old apps match the status), now
  // typed habit_day_not_open with the day's status. The skip stays.
  [SkippableFact]
  public async Task CompleteHabit_SkippedDay_Is404HabitDayNotOpen()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();
    var created = await Habits(userId).Create(userId,
      Habit(["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"]));
    var version = created.Result.Should().BeOfType<OkObjectResult>().Subject.Value
      .Should().BeOfType<HabitVersionRes>().Subject;
    var now = DateTime.UtcNow;
    var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.FindSystemTimeZoneById(Tz)));
    _db.HabitChecks.Add(new HabitCheckData
    {
      HabitId = version.HabitId, LocalDate = today, Timezone = Tz, OpensAtUtc = now.AddHours(-1),
      DeadlineUtc = now.AddHours(1), Status = HabitCheckStatusData.Skipped, SettledBy = "manual"
    });
    await _db.SaveChangesAsync();

    var controller = Habits(userId);
    Status(await controller.CompleteHabit(userId, version.Id, new CompleteHabitReq(null))).Should().Be(404);
    var problem = controller.HttpContext.Items["DomainProblemContext"].Should().BeOfType<HabitDayNotOpen>().Subject;
    problem.DayStatus.Should().Be("skipped");
    (await _db.HabitChecks.AsNoTracking().SingleAsync(c => c.HabitId == version.HabitId && c.LocalDate == today))
      .Status.Should().Be(HabitCheckStatusData.Skipped);
  }

  // ---- POST / PUT Habit: weekdays ----

  [SkippableTheory]
  [InlineData("999")]
  [InlineData("1")]
  [InlineData("Monday,Tuesday")]
  [InlineData("Funday")]
  public async Task CreateHabit_NotADayName_Is400AndNotStored(string day)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();

    var res = await Habits(userId).Create(userId, Habit([day]));

    Status(res).Should().Be(400);
    (await StoredDays(userId)).Should().BeEmpty();
  }

  // Create and update both take day names in any case, and store them as "Friday".
  [SkippableFact]
  public async Task LowercaseDay_CreatesAndUpdatesUnchanged_StoredCanonical()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();
    var controller = Habits(userId);

    var created = await controller.Create(userId, Habit(["friday", "MONDAY"]));
    var habitId = created.Result.Should().BeOfType<OkObjectResult>().Subject.Value
      .Should().BeOfType<HabitVersionRes>().Subject.HabitId;
    var updated = await controller.Update(userId, habitId,
      new UpdateHabitReq("Run 5 km", ["friday", "MONDAY"], "19:00:00", "0", null, true, Tz));

    updated.Result.Should().BeOfType<OkObjectResult>();
    (await StoredDays(userId)).Should().AllSatisfy(d => d.Should().Equal("Friday", "Monday"));
  }

  [SkippableFact]
  public async Task RepeatedDay_InAnyCase_IsStoredOnce()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();
    var controller = Habits(userId);

    var created = await controller.Create(userId, Habit(["Monday", "monday"]));
    (await StoredDays(userId)).Should().ContainSingle().Which.Should().Equal("Monday");
    var habitId = created.Result.Should().BeOfType<OkObjectResult>().Subject.Value
      .Should().BeOfType<HabitVersionRes>().Subject.HabitId;
    var updated = await controller.Update(userId, habitId,
      new UpdateHabitReq("Run 5 km", ["FRIDAY", "Monday", "friday"], "19:00:00", "0", null, true, Tz));

    updated.Result.Should().BeOfType<OkObjectResult>();
    (await StoredDays(userId)).Should().ContainEquivalentOf(new[] { "Friday", "Monday" })
      .And.AllSatisfy(d => d.Should().OnlyHaveUniqueItems());
  }

  // ---- POST / PUT Habit: times ----

  // Habit time and reminder are optional and take "HH:mm" or "HH:mm:ss". An old app's deadline is
  // ignored: every day ends at local midnight, and responses keep reporting 23:59 (as before, HH:mm:ss here).
  [SkippableFact]
  public async Task HabitTimes_AreOptional_InEitherFormat_AndDeadlineIsIgnored()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();
    var controller = Habits(userId);

    var created = await controller.Create(userId,
      new CreateHabitReq("Run 5 km", ["Monday"], null, "0", null, Tz, DeadlineTime: "20:00", HabitTime: "09:00"));
    var v = created.Result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<HabitVersionRes>().Subject;
    (v.HabitTime, v.NotificationTime, v.DeadlineTime).Should().Be(("09:00", (string?)null, "23:59:00"));

    var updated = await controller.Update(userId, v.HabitId,
      new UpdateHabitReq("Run 5 km", ["Monday"], "08:15", "0", null, true, Tz, HabitTime: "07:30:00"));
    var u = updated.Result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<HabitVersionRes>().Subject;
    (u.HabitTime, u.NotificationTime, u.DeadlineTime).Should().Be(("07:30", "08:15:00", "23:59:00"));

    var cleared = await controller.Update(userId, v.HabitId,
      new UpdateHabitReq("Run 5 km", ["Monday"], null, "0", null, true, Tz));
    var c = cleared.Result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<HabitVersionRes>().Subject;
    (c.HabitTime, c.NotificationTime).Should().Be(((string?)null, (string?)null));

    var bad = await controller.Create(userId,
      new CreateHabitReq("Run 5 km", ["Monday"], "7pm", "0", null, Tz, HabitTime: "25:00"));
    Status(bad).Should().Be(400);
    ErrorFields(controller).Should().BeEquivalentTo("NotificationTime", "HabitTime");
  }

  // ---- POST Habit: stake ----

  [SkippableTheory]
  [InlineData("21474836.48")]
  [InlineData("79228162514264337593543950335")] // decimal.MaxValue
  [InlineData("10000.01")]
  [InlineData("0.001")]
  [InlineData("5.005")]
  public async Task CreateHabit_StakeTooLargeOrFinerThanACent_Is400(string stake)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, charityId, _) = await SeedUser();

    var controller = Habits(userId);

    var res = await controller.Create(userId, Habit(["Monday"], stake, charityId));

    Status(res).Should().Be(400);
    ErrorFields(controller).Should().Contain(nameof(CreateHabitReq.Stake));
    (await StoredDays(userId)).Should().BeEmpty();
  }

  [SkippableTheory]
  [InlineData("10000.00", 1_000_000)]
  [InlineData("0.10", 10)]
  [InlineData("7.500", 750)] // more digits, no lost cent
  public async Task CreateHabit_StakeUpToTheMax_IsStored(string stake, int cents)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, charityId, _) = await SeedUser();

    var res = await Habits(userId).Create(userId, Habit(["Monday"], stake, charityId));

    res.Result.Should().BeOfType<OkObjectResult>();
    (await _db.HabitVersions.AsNoTracking().SingleAsync(v => v.Habit!.UserId == userId)).StakeCents.Should().Be(cents);
  }

  // ---- POST / PUT Habit: charity ----

  [SkippableFact]
  public async Task UnknownCharity_OnCreateAndUpdate_Is400OnCharityId()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();
    var controller = Habits(userId);
    var unknown = Guid.NewGuid();

    var create = await controller.Create(userId, Habit(["Monday"], "1.00", unknown));
    Status(create).Should().Be(400);
    ErrorFields(controller).Should().Contain(nameof(CreateHabitReq.CharityId));
    (await StoredDays(userId)).Should().BeEmpty();

    var habitId = (await controller.Create(userId, Habit(["Monday"]))).Result.Should().BeOfType<OkObjectResult>()
      .Subject.Value.Should().BeOfType<HabitVersionRes>().Subject.HabitId;
    var update = await controller.Update(userId, habitId,
      new UpdateHabitReq("Run 5 km", ["Monday"], "19:00:00", "1.00", unknown, true, Tz));
    Status(update).Should().Be(400);
    ErrorFields(controller).Should().Contain(nameof(CreateHabitReq.CharityId));
    (await _db.Habits.AsNoTracking().SingleAsync(h => h.Id == habitId)).Version.Should().Be(1, "the update rolled back");
  }

  // ---- POST / PUT Habit: money stakes switched off (Stakes:Enabled false) ----

  // A new habit can't have a money stake or a charity; a plain habit still saves and edits.
  [SkippableTheory]
  [InlineData("5.00", true, nameof(CreateHabitReq.Stake))]
  [InlineData("0", true, nameof(CreateHabitReq.CharityId))]
  public async Task StakesOff_CreateWithStakeOrCharity_Is400AndNotStored(string stake, bool charity, string field)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, charityId, _) = await SeedUser();
    var controller = Habits(userId, stakes: false);

    var res = await controller.Create(userId, Habit(["Monday"], stake, charity ? charityId : null));

    Status(res).Should().Be(400);
    ErrorFields(controller).Should().Equal(field);
    (await StoredDays(userId)).Should().BeEmpty();

    var plain = Ok(await controller.Create(userId, Habit(["Monday"])));
    Ok(await controller.Update(userId, plain.HabitId,
      new UpdateHabitReq("Read", ["Monday"], "19:00:00", "0", null, true, Tz)));
  }

  // An old staked habit stays editable while stakes are off: its stake and charity, sent unchanged
  // or left out, are kept for when stakes are switched on again. Changing them is refused.
  [SkippableFact]
  public async Task StakesOff_OldStakedHabit_EditsKeepTheStake_ChangesAre400()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, charityId, _) = await SeedUser();
    var otherCharity = Guid.NewGuid();
    _db.Charities.Add(new CharityData { Id = otherCharity, Name = $"Charity {otherCharity:N}" });
    await _db.SaveChangesAsync();
    var habitId = Ok(await Habits(userId).Create(userId, Habit(["Monday"], "10.00", charityId))).HabitId;
    var off = Habits(userId, stakes: false);
    async Task<HabitVersionData> Stored() => await _db.HabitVersions.AsNoTracking()
      .Where(v => v.HabitId == habitId).OrderByDescending(v => v.Version).FirstAsync();

    // Sent unchanged ("10" is the same amount as "10.00").
    Ok(await off.Update(userId, habitId, new UpdateHabitReq("Run 6 km", ["Monday"], "19:00:00", "10", charityId, true, Tz)));
    (await Stored()).Should().Match<HabitVersionData>(v =>
      v.Task == "Run 6 km" && v.StakeCents == 1000 && v.CharityId == charityId);

    // Left out: a missing stake keeps the stored stake and charity, whatever CharityId says.
    Ok(await off.Update(userId, habitId, new UpdateHabitReq("Run 7 km", ["Monday"], "19:00:00", null, null, true, Tz)));
    (await Stored()).Should().Match<HabitVersionData>(v =>
      v.Task == "Run 7 km" && v.StakeCents == 1000 && v.CharityId == charityId);

    // Changed, removed, or another charity: refused, and nothing is saved.
    foreach (var (stake, charity, field) in new[]
             {
               ("5.00", charityId, nameof(UpdateHabitReq.Stake)),
               ("0", charityId, nameof(UpdateHabitReq.Stake)),
               ("10.00", otherCharity, nameof(UpdateHabitReq.CharityId)),
             })
    {
      var res = await off.Update(userId, habitId,
        new UpdateHabitReq("Run 8 km", ["Monday"], "19:00:00", stake, charity, true, Tz));
      Status(res).Should().Be(400);
      ErrorFields(off).Should().Equal(field);
    }

    (await Stored()).Should().Match<HabitVersionData>(v =>
      v.Task == "Run 7 km" && v.StakeCents == 1000 && v.CharityId == charityId);
  }

  // ---- POST / PUT Habit: picture key ----

  private static HabitVersionRes Ok(ActionResult<HabitVersionRes> r) =>
    r.Result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<HabitVersionRes>().Subject;

  private static UpdateHabitReq Edit(string? pictureKey) =>
    new("Run 5 km", ["Monday"], null, "0", null, true, Tz, PictureKey: pictureKey);

  private Task<string?> StoredPictureKey(Guid habitId) =>
    _db.Habits.AsNoTracking().Where(h => h.Id == habitId).Select(h => h.PictureKey).SingleAsync();

  // The key is the habit's: create sets it (trimmed); an update without one (an older app build),
  // or with null or blank, keeps it; a new key replaces it. Any well-shaped key is accepted, as
  // the app owns the list. Every habit response returns it.
  [SkippableFact]
  public async Task PictureKey_SetOnCreate_KeptUnlessReplaced()
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();
    var controller = Habits(userId);

    var created = Ok(await controller.Create(userId,
      new CreateHabitReq("Run 5 km", ["Monday"], null, "0", null, Tz, PictureKey: "  run_5k-2  ")));
    created.PictureKey.Should().Be("run_5k-2");
    (await StoredPictureKey(created.HabitId)).Should().Be("run_5k-2");

    Ok(await controller.Update(userId, created.HabitId,
      new UpdateHabitReq("Run 5 km", ["Monday"], null, "0", null, true, Tz))).PictureKey.Should().Be("run_5k-2");
    Ok(await controller.Update(userId, created.HabitId, Edit(null))).PictureKey.Should().Be("run_5k-2");
    Ok(await controller.Update(userId, created.HabitId, Edit("   "))).PictureKey.Should().Be("run_5k-2");
    (await StoredPictureKey(created.HabitId)).Should().Be("run_5k-2");

    var replaced = Ok(await controller.Update(userId, created.HabitId, Edit("not-a-known-picture")));
    replaced.PictureKey.Should().Be("not-a-known-picture");
    replaced.Version.Should().Be(5);
    Ok(await controller.GetCurrentHabitVersion(userId, created.HabitId)).PictureKey.Should().Be("not-a-known-picture");

    var plain = Ok(await controller.Create(userId, Habit(["Monday"])));
    plain.PictureKey.Should().BeNull();
    var listed = (await controller.SearchHabits(userId, new SearchHabitQuery(null, null, null, null, 10, 0)))
      .Result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<List<HabitVersionRes>>().Subject;
    listed.ToDictionary(h => h.HabitId, h => h.PictureKey).Should().Equal(new Dictionary<Guid, string?>
    {
      [created.HabitId] = "not-a-known-picture", [plain.HabitId] = null
    });
  }

  [SkippableTheory]
  [InlineData("Run")]
  [InlineData("run 5k")]
  [InlineData("run.5k")]
  [InlineData("caf\u00e9")]
  [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 33 characters
  public async Task PictureKey_BadShape_Is400AndNotStored(string key)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, _) = await SeedUser();

    var create = Habits(userId);
    Status(await create.Create(userId,
      new CreateHabitReq("Run 5 km", ["Monday"], null, "0", null, Tz, PictureKey: key))).Should().Be(400);
    ErrorFields(create).Should().Contain("PictureKey");
    (await StoredDays(userId)).Should().BeEmpty();

    var created = Ok(await Habits(userId).Create(userId,
      new CreateHabitReq("Run 5 km", ["Monday"], null, "0", null, Tz, PictureKey: new string('k', 32))));
    var update = Habits(userId);
    Status(await update.Update(userId, created.HabitId, Edit(key))).Should().Be(400);
    ErrorFields(update).Should().Contain("PictureKey");
    (await StoredPictureKey(created.HabitId)).Should().Be(new string('k', 32));
  }

  // ---- PUT Configuration/{userId}/{id}: timezone ----

  [SkippableTheory]
  [InlineData("Mars/Olympus")]
  [InlineData("")]
  [InlineData("   ")]
  public async Task UpdateConfiguration_NotATimezone_Is400AndNotStored(string timezone)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, configId) = await SeedUser();

    var res = await Configurations(userId).UpdateForUser(userId, configId, new UpdateConfigurationReq(timezone));

    Status(res).Should().Be(400);
    (await _db.Configurations.AsNoTracking().SingleAsync(c => c.Id == configId)).Timezone.Should().Be(Tz);
  }

  [SkippableTheory]
  [InlineData("America/New_York")]
  [InlineData("UTC")]           // neon's fallback on first sign-in
  [InlineData("Asia/Calcutta")] // a legacy link name, still sent by older phones
  public async Task UpdateConfiguration_RealTimezone_IsStored(string timezone)
  {
    Skip.If(_conn == null, SkipReason);
    var (userId, _, configId) = await SeedUser();

    var res = await Configurations(userId).UpdateForUser(userId, configId, new UpdateConfigurationReq(timezone));

    res.Result.Should().BeOfType<OkObjectResult>();
    (await _db.Configurations.AsNoTracking().SingleAsync(c => c.Id == configId)).Timezone.Should().Be(timezone);
  }

  // ---- POST Configuration and POST Configuration/{userId}: one configuration per user ----

  [SkippableTheory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task CreateConfiguration_Twice_Is409_KeepsTheFirstAndSyncsItsClaimOnly(bool forUser)
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUserWithoutConfiguration();
    var claims = new ClaimRecorder();

    Task<ActionResult<ConfigurationPrincipalRes>> Create(string timezone)
    {
      var controller = Configurations(userId, claims);
      var req = new CreateConfigurationReq(timezone);
      return forUser ? controller.CreateForUser(userId, req) : controller.Create(req);
    }

    var first = await Create("UTC");
    var second = await Create("Europe/London");

    var created = first.Result.Should().BeOfType<OkObjectResult>().Subject.Value
      .Should().BeOfType<ConfigurationPrincipalRes>().Subject;
    Status(second).Should().Be(409);
    (await _db.Configurations.AsNoTracking().Where(c => c.UserId == userId).ToListAsync())
      .Should().ContainSingle().Which.Timezone.Should().Be("UTC");
    claims.Set.Should().Equal((userId, created.Id));
  }

  private sealed class AnyPlan : ISubscriptionService
  {
    public Task<Result<string>> GetUserTier(string userId) => Task.FromResult<Result<string>>("ultimate");
    public Task<Result<int>> GetLimitForTier(string tier, string key) => Task.FromResult<Result<int>>(100);
  }

  // Records the configuration claims synced to Logto.
  private sealed class ClaimRecorder : IAuthManagement
  {
    public List<(string UserId, string ConfigurationId)> Set { get; } = [];

    public Task<Result<Unit>> SetClaim(string userId, string claimKey, string claimValue)
    {
      this.Set.Add((userId, claimValue));
      return Task.FromResult<Result<Unit>>(new Unit());
    }

    public Task<Result<Unit>> AssignRole(string userId, string roleId) => throw new NotImplementedException();
    public Task<Result<Unit>> RemoveRole(string userId, string roleId) => throw new NotImplementedException();
    public Task<Result<Unit>> RemoveClaim(string userId, string claimKey) => throw new NotImplementedException();
    public Task<Result<Unit>> DeleteUser(string userId) => throw new NotImplementedException();
    public Task<Result<string>> CreateOneTimeToken(string email, int expiresInSeconds) => throw new NotImplementedException();
  }
}
