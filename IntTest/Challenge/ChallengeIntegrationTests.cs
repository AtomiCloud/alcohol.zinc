using App.Modules.Challenge.Data;
using App.Modules.Check.Data;
using App.Modules.Configurations.Data;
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
using Domain.Circle;
using Domain.Entitlement;
using Domain.Habit;
using Domain.Notification;
using Domain.Proof;
using IntTest.Check;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Challenge;

// Circles and challenges over a real Postgres (PENALTY_TEST_DB), driven through the real check
// scheduler, so streaks, grace days, inbox items and slots come from real checks.
public class ChallengeIntegrationTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed challenge tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(ChallengeIntegrationTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  // Monday 1 March 2027 at noon in Singapore. Daily habit starting Thursday 4 March for 1 week.
  private static readonly DateTime Now = new(2027, 3, 1, 4, 0, 0, DateTimeKind.Utc);
  private static readonly DateOnly Thu = new(2027, 3, 4);
  private static readonly DateOnly Sat = new(2027, 3, 6);
  private const string Walk20 = "Walk 20 min";
  private const string Sg = "Asia/Singapore";
  private const string La = "America/Los_Angeles";

  private static readonly string[] Daily =
    ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

  private readonly int _slotLimit = 2;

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

  private sealed class Plan(Func<int> slots) : IEntitlementService
  {
    public Task<Result<Quota>> HabitQuota(string userId) =>
      Task.FromResult<Result<Quota>>(new Quota("free", EntitlementKeys.HabitsMax, 2));
    public Task<Result<Quota>> ChallengeQuota(string userId) =>
      Task.FromResult<Result<Quota>>(new Quota("free", EntitlementKeys.ChallengesMax, slots()));
    public Task<Result<Quota>> HabitQuotaFor(string tier) => throw new NotImplementedException();
    public Task<Result<Quota>> SkipQuota(string userId) => throw new NotImplementedException();
    public Task<Result<Quota>> VacationWindowQuota(string userId) => throw new NotImplementedException();
    public Task<Result<Quota>> VacationMaxDaysQuota(string userId) => throw new NotImplementedException();
    public Task<Result<int>> GetFreezeCapForUser(string userId, int userMaxStreak) => throw new NotImplementedException();
    public Task<Result<Unit>> EnsureHabitsAllowed(string userId) => throw new NotImplementedException();
    public Task<Result<Unit>> EnsureProofPluginAllowed(string userId, PluginManifest plugin) =>
      throw new NotImplementedException();
  }

  private InboxService Inbox() => new(new InboxRepository(_db, NullLogger<InboxRepository>.Instance));

  private ChallengeService Challenges() => new(new ChallengeRepository(_db, NullLogger<ChallengeRepository>.Instance),
    new CircleRepository(_db, NullLogger<CircleRepository>.Instance), new Plan(() => _slotLimit),
    new HabitRepository(_db, NullLogger<HabitRepository>.Instance), Checks.Settle, Inbox(),
    NullLogger<ChallengeService>.Instance);

  private CircleService Circles() => new(new CircleRepository(_db, NullLogger<CircleRepository>.Instance),
    new FriendRepository(_db, NullLogger<FriendRepository>.Instance), Challenges(), Inbox(),
    NullLogger<CircleService>.Instance);

  // The real check service, telling challenges about each check-in (as DI wires it).
  private CheckService CheckService() => new(new CheckRepository(_db, NullLogger<CheckRepository>.Instance),
    new VacationRepository(_db, NullLogger<VacationRepository>.Instance),
    Checks.FreezeCap(_db, new Checks.FreezeBase(1000)), new StakeRegistry([]), Checks.Setup(_db), Checks.Settle,
    NullLogger<CheckService>.Instance, [Challenges()]);

  private async Task<string> User(string name, string timezone)
  {
    _db.Users.Add(new UserData { Id = name, Username = name, Email = $"{name}@test.local" });
    _db.Configurations.Add(new ConfigurationData { UserId = name, Timezone = timezone });
    await _db.SaveChangesAsync();
    return name;
  }

  private static ChallengeHabitChoice Habit(string tz) => new() { Timezone = tz, Stake = 0 };

  private static ChallengeRecord Walk(DateOnly start, int weeks = 1) =>
    new() { Task = Walk20, DaysOfWeek = Daily, StartDate = start, Weeks = weeks };

  // Mia (Singapore) owns Lunch crew; Sam (Los Angeles) joins it through Mia's invite.
  private async Task<Guid> LunchCrew(params string[] others)
  {
    var circle = (await Circles().Create("mia", new CircleRecord { Name = "Lunch crew" }, [.. others], Now)).Get();
    foreach (var o in others)
    {
      var invite = (await _db.CircleInvites.AsNoTracking().SingleAsync(i => i.InviteeUserId == o)).Id;
      (await Circles().Join(o, new JoinTicket(invite, null), null, null, Now)).IsSuccess().Should().BeTrue();
    }

    return circle.Id;
  }

  private async Task Report(string userId, Guid habitId, DateTime at) =>
    (await CheckService().Report(userId, habitId, Checks.Manual(at), at)).Get().Should().NotBeNull();

  private Task<List<InboxNotificationData>> Items(string userId, string kind) =>
    _db.InboxNotifications.AsNoTracking().Where(n => n.UserId == userId && n.Kind == kind).ToListAsync();

  [SkippableFact]
  public async Task TwoTimeZones_GraceDayHoldsOnce_FullDayAddsOne_SecondMissResets()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia", Sg);
    await User("sam", La);
    var circleId = await LunchCrew("sam");

    // Wednesday is under 48 hours away in Singapore; Thursday works.
    var tooSoon = await Challenges().Create("mia", circleId, Walk(Thu.AddDays(-1)), ["sam"], Habit(Sg), Now);
    tooSoon.FailureOrDefault().Should().BeOfType<ChallengeException>()
      .Which.EarliestStartDate.Should().Be(Thu);
    var challenge = (await Challenges().Create("mia", circleId, Walk(Thu), ["sam"], Habit(Sg), Now)).Get();
    challenge.Principal.JoinDeadlineUtc.Should().Be(new DateTime(2027, 3, 3, 16, 0, 0, DateTimeKind.Utc));
    var id = challenge.Principal.Id;
    var samJoin = (await Challenges().Join("sam", id, Habit(La), Now)).Get()!;
    (await Challenges().Join("sam", id, Habit(La), Now)).Get()!.HabitId.Should().Be(samJoin.HabitId,
      "joining twice creates no second habit");
    var miaHabit = (await _db.ChallengeParticipants.AsNoTracking().SingleAsync(p => p.UserId == "mia")).HabitId!.Value;
    var samHabit = samJoin.HabitId!.Value;

    // Sam's phone moves to Tokyo; the challenge keeps Los Angeles.
    await _db.Configurations.Where(c => c.UserId == "sam")
      .ExecuteUpdateAsync(s => s.SetProperty(c => c.Timezone, "Asia/Tokyo"));

    // Joining closes at Singapore's Thursday midnight.
    var t1 = new DateTime(2027, 3, 3, 16, 30, 0, DateTimeKind.Utc);
    await Challenges().Tick(t1);
    (await _db.Challenges.AsNoTracking().SingleAsync()).Status.Should().Be((int)ChallengeStatus.Active);
    await CheckService().OpenUpcoming(t1);
    (await _db.HabitChecks.AsNoTracking().Where(c => c.HabitId == samHabit).Select(c => c.LocalDate).ToListAsync())
      .Should().Equal([Thu], "no check before the start date");
    (await _db.HabitChecks.AsNoTracking().SingleAsync(c => c.HabitId == samHabit)).Timezone.Should().Be(La);

    // Thursday: Mia walks at 10:00 in Singapore. Sam's inbox updates at once; Sam forgets.
    await Report("mia", miaHabit, new DateTime(2027, 3, 4, 2, 0, 0, DateTimeKind.Utc));
    var item = (await Items("sam", InboxKinds.ChallengeDay)).Single();
    (item.Title, item.Body, item.ReadAtUtc).Should().Be(("mia finished", $"{Walk20} · Your check is still open.", null));
    (await Items("mia", InboxKinds.ChallengeDay)).Should().BeEmpty("nobody else finished for Mia to hear about");
    await Inbox().MarkRead("sam", item.Id);

    // Friday 09:00 UTC: Thursday has closed in Los Angeles too.
    var t2 = new DateTime(2027, 3, 5, 9, 0, 0, DateTimeKind.Utc);
    await CheckService().OpenUpcoming(t2);
    await CheckService().CloseDue(t2);
    await Challenges().Tick(t2);
    var c = await _db.Challenges.AsNoTracking().SingleAsync();
    (c.CurrentStreak, c.ConfirmedThrough).Should().Be((0, Thu));
    (await _db.ChallengeDays.AsNoTracking().SingleAsync()).Result.Should().Be((int)DayResult.Held);
    (await _db.ChallengeParticipants.AsNoTracking().SingleAsync(p => p.UserId == "sam")).GraceUsedOn.Should().Be(Thu);
    var held = (await Items("sam", InboxKinds.ChallengeDay)).Single();
    (held.Id, held.Title, held.ReadAtUtc).Should().Be((item.Id, "Streak held", null),
      "one item per challenge and date, unread again");
    (await Items("sam", InboxKinds.ChallengeGraceUsed)).Should().ContainSingle();
    (await Items("mia", InboxKinds.ChallengeGraceUsed)).Should().BeEmpty("only the person who used it is told");

    // Mia sees Sam's Thursday as protected; Sam sees his own grace day.
    var miaThu = (await Challenges().History("mia", id, t2)).Get()!.Single(d => d.Date == Thu);
    miaThu.Members.Single(m => m.User.UserId == "sam").Status.Should().Be("protected");
    miaThu.MyGraceUsed.Should().BeNull();
    var samThu = (await Challenges().History("sam", id, t2)).Get()!.Single(d => d.Date == Thu);
    samThu.Members.Single(m => m.User.UserId == "sam").Status.Should().Be("grace_used");

    // Friday: both walk. Mia first; at 02:30 in Los Angeles Sam's check is open, so Mia nudges once.
    await Report("mia", miaHabit, new DateTime(2027, 3, 5, 10, 0, 0, DateTimeKind.Utc));
    var nudgeAt = new DateTime(2027, 3, 5, 10, 30, 0, DateTimeKind.Utc);
    var view = (await Challenges().View("mia", id, nudgeAt)).Get()!;
    view.Day!.Members.Single(m => m.User.UserId == "sam").CanNudge.Should().BeTrue();
    (await Challenges().Nudge("mia", id, "sam", nudgeAt)).Get().Should().Be(NudgeDelivery.Inbox);
    (await Challenges().Nudge("mia", id, "sam", nudgeAt)).FailureOrDefault().Should().BeOfType<ChallengeException>()
      .Which.Error.Should().Be(ChallengeError.AlreadyNudged);
    var notOpen = (await Challenges().Nudge("sam", id, "mia", nudgeAt)).FailureOrDefault();
    ((ChallengeException)notOpen).Reason.Should().Be("done", "a finished member is never nudged");
    (await Challenges().View("mia", id, nudgeAt)).Get()!.Day!.Members.Single(m => m.User.UserId == "sam")
      .Should().Match<MemberDay>(m => m.Nudged && !m.CanNudge);
    (await Items("sam", InboxKinds.ChallengeDay)).Single(n => n.Data!.Contains("2027-03-05")).Title
      .Should().Be("mia nudged you");
    await Report("sam", samHabit, new DateTime(2027, 3, 5, 20, 0, 0, DateTimeKind.Utc));
    (await Items("mia", InboxKinds.ChallengeDay)).Single(n => n.Data!.Contains("2027-03-05")).Title
      .Should().Be("Everyone finished");

    // Saturday: Mia walks, Sam forgets again with no grace day left. A muted Sam can't be nudged.
    (await Challenges().Mute("sam", id, true)).Get().Should().NotBeNull();
    var satNudge = new DateTime(2027, 3, 6, 18, 0, 0, DateTimeKind.Utc);
    await CheckService().OpenUpcoming(satNudge);
    ((ChallengeException)(await Challenges().Nudge("mia", id, "sam", satNudge)).FailureOrDefault()).Reason
      .Should().Be("muted");
    await Report("mia", miaHabit, new DateTime(2027, 3, 6, 2, 0, 0, DateTimeKind.Utc));

    var t3 = new DateTime(2027, 3, 7, 9, 0, 0, DateTimeKind.Utc);
    await CheckService().OpenUpcoming(t3);
    await CheckService().CloseDue(t3);
    await Challenges().Tick(t3);
    c = await _db.Challenges.AsNoTracking().SingleAsync();
    (c.CurrentStreak, c.BestStreak, c.ConfirmedThrough).Should().Be((0, 1, Sat));
    (await _db.ChallengeDays.AsNoTracking().OrderBy(d => d.Date).Select(d => d.Result).ToListAsync())
      .Should().Equal((int)DayResult.Held, (int)DayResult.EveryoneFinished, (int)DayResult.Reset);
    var final = (await Challenges().View("mia", id, t3)).Get()!;
    final.Challenge.Principal.Streak.Best.Should().Be(1);
  }

  // The shared task, days and locked timezone don't change, and the habit can't be turned off or
  // deleted: leaving the challenge is the way out. The reminder and stake stay editable.
  [SkippableFact]
  public async Task ChallengeHabit_KeepsItsSharedParts()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia", Sg);
    await User("sam", Sg);
    var circleId = await LunchCrew("sam");
    await Challenges().Create("mia", circleId, Walk(Thu), ["sam"], Habit(Sg), Now);
    var habitId = (await _db.Habits.AsNoTracking().SingleAsync(h => h.UserId == "mia")).Id;
    var habits = new HabitService(new HabitRepository(_db, NullLogger<HabitRepository>.Instance), null!,
      CheckService(), null!, null!, NullLogger<HabitService>.Instance);
    var current = (await habits.GetCurrentHabitVersion("mia", habitId)).Get()!.Record;

    foreach (var change in new[]
             {
               current with { Task = "Run" }, current with { DaysOfWeek = ["Monday"] },
               current with { Timezone = "Asia/Tokyo" }
             })
      (await habits.Update("mia", habitId, change, true)).FailureOrDefault().Should()
        .BeOfType<ChallengeException>().Which.Error.Should().Be(ChallengeError.HabitLocked);
    (await habits.Update("mia", habitId, current, false)).FailureOrDefault().Should().BeOfType<ChallengeException>();
    (await habits.Delete(habitId, "mia")).FailureOrDefault().Should().BeOfType<ChallengeException>();

    var reminder = current with { NotificationTime = new TimeOnly(12, 0), DaysOfWeek = [.. current.DaysOfWeek.Reverse()] };
    (await habits.Update("mia", habitId, reminder, true)).Get()!.Record.NotificationTime.Should().Be(new TimeOnly(12, 0));
  }

  [SkippableFact]
  public async Task Slots_AreSeparateFromHabits_AndFreeWhenACancelledChallengeEnds()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia", Sg);
    await User("sam", Sg);
    await User("jo", Sg);
    // Mia is on Free with 2 of 2 personal habits.
    foreach (var n in new[] { 1, 2 })
    {
      var h = new HabitData { UserId = "mia", Version = 1, Enabled = true };
      _db.Habits.Add(h);
      _db.HabitVersions.Add(new HabitVersionData
      {
        HabitId = h.Id, CharityId = null, Version = 1, Task = $"Habit {n}", DaysOfWeek = Daily, Timezone = Sg,
        StakeCents = 0, StakeCurrency = "USD", RatioBasisPoints = 10000
      });
    }

    await _db.SaveChangesAsync();
    var circleId = await LunchCrew("sam", "jo");

    var first = await Challenges().Create("mia", circleId, Walk(Thu), ["sam"], Habit(Sg), Now);
    first.IsSuccess().Should().BeTrue("a Free user at 2 of 2 personal habits can still host");
    var second = await Challenges().Create("mia", circleId, Walk(Thu.AddDays(7)), ["jo"], Habit(Sg), Now);
    second.IsSuccess().Should().BeTrue();
    var full = (await Challenges().Create("mia", circleId, Walk(Thu, 4), ["jo"], Habit(Sg), Now)).FailureOrDefault();
    full.Should().BeOfType<ChallengeException>().Which.Slots.Should()
      .Be(new ChallengeSlots("free", 2, 2, Thu.AddDays(7)));

    (await new HabitRepository(_db, NullLogger<HabitRepository>.Instance).CountHabitsForUser("mia")).Get()
      .Should().Be(2, "challenge habits never count toward HabitsMax");
    (await Challenges().PersonalHabits("mia")).Get().Should().Be(new PersonalHabits(2, 2));

    // Nobody joins the first challenge: at its deadline it is cancelled and Mia's slot frees.
    await Challenges().Tick(first.Get().Principal.JoinDeadlineUtc.AddMinutes(1));
    (await _db.Challenges.AsNoTracking().SingleAsync(x => x.Id == first.Get().Principal.Id)).Status
      .Should().Be((int)ChallengeStatus.Cancelled);
    (await _db.Habits.AsNoTracking().SingleAsync(h => h.ChallengeId == first.Get().Principal.Id)).DeletedAt
      .Should().NotBeNull();
    (await Challenges().Slots("mia")).Get().Used.Should().Be(1);
    (await Items("sam", InboxKinds.ChallengeCancelled)).Should().ContainSingle().Which.Title.Should().Be("We needed 2 people");
    (await _db.CircleMembers.CountAsync(m => m.CircleId == circleId)).Should().Be(3, "everyone keeps the circle");

    // Mia cancels the second one herself: Jo hears who cancelled, Mia gets no new item, the slot frees.
    (await Challenges().Cancel("mia", second.Get().Principal.Id, Now)).Get().Should().NotBeNull();
    (await Items("jo", InboxKinds.ChallengeCancelled)).Should().ContainSingle().Which.Title
      .Should().Be("mia cancelled the challenge");
    (await Items("mia", InboxKinds.ChallengeCancelled)).Should().ContainSingle("only the automatic cancel tells the host")
      .Which.Title.Should().Be("We needed 2 people");
    (await Challenges().Slots("mia")).Get().Used.Should().Be(0);
  }

  [SkippableFact]
  public async Task OwnerLink_HoldsTenPeople_AndAResetStopsTheOldCode()
  {
    Skip.If(_conn == null, SkipReason);
    await User("mia", Sg);
    var circleId = await LunchCrew();
    var link = (await Circles().GetLink("mia", circleId, null, Now)).Get();
    (await Circles().GetLink("mia", circleId, null, Now)).Get().Code.Should().Be(link.Code, "one live link");
    (await Circles().PreviewLink(link.Code.ToUpperInvariant(), Now)).Get()!.CircleName.Should().Be("Lunch crew");

    for (var i = 1; i <= 9; i++)
    {
      var u = await User($"p{i}", Sg);
      (await Circles().Join(u, new JoinTicket(null, link.Code), null, null, Now)).IsSuccess().Should().BeTrue();
    }

    var late = await User("p10", Sg);
    (await Circles().Join(late, new JoinTicket(null, link.Code), null, null, Now)).FailureOrDefault()
      .Should().BeOfType<ChallengeException>().Which.Error.Should().Be(ChallengeError.CircleFull);
    (await Circles().Join("p1", new JoinTicket(null, link.Code), null, null, Now)).IsSuccess()
      .Should().BeTrue("a member opening the link again changes nothing");

    var reset = (await Circles().ResetLink("mia", circleId, null, Now)).Get();
    reset.Code.Should().NotBe(link.Code);
    (await Circles().Preview(late, new JoinTicket(null, link.Code), Now)).FailureOrDefault()
      .Should().BeOfType<ChallengeException>().Which.Error.Should().Be(ChallengeError.InviteLinkRevoked);
    (await Circles().PreviewLink(link.Code, Now)).Get().Should().BeNull();
    (await Circles().PreviewLink(reset.Code, Now.AddDays(8))).Get().Should().BeNull("links expire after 7 days");
    (await Circles().Join("p2", new JoinTicket(null, reset.Code), null, null, Now.AddDays(8))).FailureOrDefault()
      .Should().BeOfType<ChallengeException>().Which.Error.Should().Be(ChallengeError.InviteExpired);
  }
}
