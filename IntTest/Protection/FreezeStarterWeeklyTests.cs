using System.Security.Claims;
using System.Text.Json;
using App.Modules.Check.Data;
using App.Modules.Configurations.Data;
using App.Modules.Habit.Data;
using App.Modules.Protection;
using App.Modules.Protection.API.V1;
using App.Modules.Protection.Data;
using App.Modules.Subscription;
using App.Modules.Subscription.API.V1;
using App.Modules.Subscription.Data;
using App.Modules.Users.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Protection;
using Domain.Subscription;
using IntTest.Check;
using IntTest.Penalty;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Protection;

// starter-weekly-v1 (ClickUp z91464t72r) against a real Postgres (PENALTY_TEST_DB): starter
// allowance, hard caps 0/3/5, one freeze per perfect Sunday–Saturday week, the worker, the races
// the user's lock must serialise, and the bridge (no marker = legacy behaviour).
public class FreezeStarterWeeklyTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed freeze tests.";

  // The legacy base cap the stub plan reports; V2 must ignore it.
  private const int LegacyBase = 1000;

  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(FreezeStarterWeeklyTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;
  private readonly List<MainDbContext> _contexts = [];

  public async Task InitializeAsync()
  {
    if (_conn == null) return;
    _db = PenaltyIntegrationTests.NewContext(_conn);
    _owned = await TestDb.CreateAsync(_conn);
  }

  public async Task DisposeAsync()
  {
    if (_conn == null) return;
    foreach (var c in _contexts) await c.DisposeAsync();
    if (_owned != null) await _owned.DisposeAsync();
    await _db.DisposeAsync();
  }

  // ---------------------------------------------------------------------------
  // Helpers
  // ---------------------------------------------------------------------------

  private MainDbContext Ctx()
  {
    var c = PenaltyIntegrationTests.NewContext(_conn!);
    _contexts.Add(c);
    return c;
  }

  // A fresh service over its own context, as one request or worker scope would have.
  private FreezeCapService Svc() => Checks.FreezeCap(Ctx(), new Checks.FreezeBase(LegacyBase));

  private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

  // The Sunday n weeks before this week's Sunday (n = -1 is next Sunday).
  private static DateOnly WeeksAgo(int n) => Today.AddDays(-(int)Today.DayOfWeek - 7 * n);

  private static DateTime Utc(DateOnly d) => DateTime.SpecifyKind(d.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

  private async Task Activate()
  {
    _db.PolicyActivations.Add(new PolicyActivationData
    {
      Key = FreezePolicies.StarterWeeklyV1, ActivatedAtUtc = DateTime.UtcNow
    });
    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();
  }

  private async Task<string> SeedUser(string tier, int? freezes = null, int claimed = 0, DateOnly? earning = null)
  {
    var userId = $"user-{Guid.NewGuid():N}";
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    _db.Configurations.Add(new ConfigurationData { UserId = userId, Timezone = "UTC" });
    if (tier != SubscriptionService.FreeTier)
      _db.UserSubscriptions.Add(new UserSubscriptionData
      {
        UserId = userId, Tier = tier, Status = (int)SubscriptionStatus.Active,
        PeriodStart = DateTime.UtcNow.AddDays(-1), PeriodEnd = DateTime.UtcNow.AddMonths(1),
        CancelAtPeriodEnd = false
      });
    if (freezes is { } f)
      _db.UserProtections.Add(new UserProtectionData
      {
        UserId = userId, FreezeCurrent = f, StarterAllowanceClaimed = claimed, EarningStartsOn = earning
      });
    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();
    return userId;
  }

  // A paid user already past their starter grant, earning from the week two weeks ago.
  private Task<string> EarningUser(string tier = "pro", int balance = 0) =>
    SeedUser(tier, balance, tier == "pro" ? 3 : 5, WeeksAgo(2));

  private async Task<Guid> SeedHabit(string userId, bool deleted = false)
  {
    var id = Guid.NewGuid();
    _db.Habits.Add(new HabitData
    {
      Id = id, UserId = userId, Version = 1, Enabled = !deleted, DeletedAt = deleted ? DateTime.UtcNow : null
    });
    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();
    return id;
  }

  // One check per status, on consecutive days from the week's Sunday.
  private async Task SeedWeek(Guid habitId, DateOnly week, params HabitCheckStatusData[] days)
  {
    for (var i = 0; i < days.Length; i++)
    {
      var d = week.AddDays(i);
      _db.HabitChecks.Add(new HabitCheckData
      {
        HabitId = habitId, LocalDate = d, Timezone = "UTC", OpensAtUtc = Utc(d), DeadlineUtc = Utc(d.AddDays(1)),
        Status = days[i]
      });
    }

    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();
  }

  private async Task<UserProtectionData> Row(string userId)
  {
    await using var c = PenaltyIntegrationTests.NewContext(_conn!);
    return await c.UserProtections.AsNoTracking().SingleAsync(x => x.UserId == userId);
  }

  private async Task<List<UserFreezeWeekAwardData>> Awards(string userId)
  {
    await using var c = PenaltyIntegrationTests.NewContext(_conn!);
    return await c.UserFreezeWeekAwards.AsNoTracking().Where(x => x.UserId == userId).OrderBy(x => x.WeekStart)
      .ToListAsync();
  }

  private async Task<int> Notices(string userId)
  {
    await using var c = PenaltyIntegrationTests.NewContext(_conn!);
    return await c.InboxNotifications.CountAsync(x => x.UserId == userId && x.DedupeKey == $"freeze-policy-v1:{userId}");
  }

  private static ProtectionController Controller(IFreezeCapService svc, string userId) => new(null!, svc, null!)
  {
    ControllerContext = new ControllerContext
    {
      HttpContext = new DefaultHttpContext
      {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, userId)], "test"))
      }
    }
  };

  private static readonly HabitCheckStatusData Done = HabitCheckStatusData.Done;
  private static readonly HabitCheckStatusData Vacation = HabitCheckStatusData.Vacation;

  // ---------------------------------------------------------------------------
  // Starter allowance and caps
  // ---------------------------------------------------------------------------

  [SkippableTheory]
  [InlineData("free", 0)]
  [InlineData("pro", 3)]
  [InlineData("ultimate", 5)]
  public async Task Starter_NewUser_GetsTierAllowanceOnce(string tier, int expected)
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser(tier);

    var first = (await Svc().Reconcile(userId)).Get();
    var second = (await Svc().Reconcile(userId)).Get();

    first.Should().Be(new FreezeBalance(expected, expected, FreezePolicies.StarterWeeklyV1));
    second.Should().Be(first, "a second read never grants again");
    (await Row(userId)).StarterAllowanceClaimed.Should().Be(expected);
    (await Notices(userId)).Should().Be(tier == "free" ? 0 : 1);
  }

  [SkippableFact]
  public async Task Starter_ProThenUltimate_AddsOnlyTheUnclaimedTwo()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro");
    (await Svc().Reconcile(userId)).Get().Balance.Should().Be(3);
    (await Svc().Spend(userId, Today.AddDays(-3))).Get().Should().BeTrue();

    await _db.UserSubscriptions.Where(x => x.UserId == userId)
      .ExecuteUpdateAsync(s => s.SetProperty(x => x.Tier, "ultimate"));
    var after = (await Svc().Reconcile(userId)).Get();

    after.Should().Be(new FreezeBalance(4, 5, FreezePolicies.StarterWeeklyV1), "2 left + the unclaimed 2, not a full 5");
    (await Row(userId)).StarterAllowanceClaimed.Should().Be(5);
  }

  [SkippableFact]
  public async Task Starter_LapseThenRepurchase_CutStaysAndNoSecondAllowance()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro", freezes: 3, claimed: 3, earning: WeeksAgo(2));

    await _db.UserSubscriptions.Where(x => x.UserId == userId)
      .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, (int)SubscriptionStatus.Cancelled));
    (await Svc().Reconcile(userId)).Get().Should().Be(new FreezeBalance(0, 0, FreezePolicies.StarterWeeklyV1));

    await _db.UserSubscriptions.Where(x => x.UserId == userId)
      .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, (int)SubscriptionStatus.Active));
    var back = (await Svc().OnPaidPurchase(userId)).Get();

    back.Should().Be(new FreezeBalance(0, 3, FreezePolicies.StarterWeeklyV1), "the cut is permanent; the mark stays 3");
    var row = await Row(userId);
    row.StarterAllowanceClaimed.Should().Be(3);
    row.EarningStartsOn.Should().Be(WeeksAgo(-1), "a new purchase restarts earning at the next full Sunday");
  }

  // The ticket's rollout examples: existing balances 0, 1 and 30 become 5, 3 and 5.
  [SkippableTheory]
  [InlineData("ultimate", 0, 5)]
  [InlineData("pro", 1, 3)]
  [InlineData("ultimate", 30, 5)]
  [InlineData("free", 7, 0)]
  public async Task Rollout_ExistingBalancesZeroOneThirty_BecomeFiveThreeFive(string tier, int before, int expected)
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser(tier, freezes: before);
    await Activate();

    var res = (await Svc().Reconcile(userId)).Get();

    res.Balance.Should().Be(expected);
    var row = await Row(userId);
    row.FreezeCurrent.Should().Be(expected);
    row.EarningStartsOn.Should().Be(tier == "free" ? null : WeeksAgo(-1));
    await using var c = PenaltyIntegrationTests.NewContext(_conn!);
    var notice = await c.InboxNotifications.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId);
    if (tier == "free") notice.Should().BeNull();
    else
    {
      notice!.Kind.Should().Be("freeze_policy");
      notice.Title.Should().Be("Your freeze balance is ready");
      notice.Data.Should().Be($"{{\"balance\":{expected},\"cap\":{expected}}}");
      if (before > expected) notice.Body.Should().Contain($"cut from {before} to {expected}");
    }
  }

  // The legacy cap (plan base + streak bonus) no longer applies: a big base can't lift 3 or 5.
  [SkippableTheory]
  [InlineData("pro", 3)]
  [InlineData("ultimate", 5)]
  public async Task Cap_LongStreakStill3Or5(string tier, int cap)
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser(tier, freezes: 40, claimed: cap, earning: WeeksAgo(2));

    (await Svc().Reconcile(userId)).Get().Should().Be(new FreezeBalance(cap, cap, FreezePolicies.StarterWeeklyV1));
  }

  // ---------------------------------------------------------------------------
  // Weekly earning
  // ---------------------------------------------------------------------------

  [SkippableFact]
  public async Task Week_TwoHabitsAllDone_CreditsOneForTheAccount()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done, Done);
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done);

    var run = (await Svc().EvaluateWeeks(userId, 4)).Get();

    run.Credited.Should().Be(1);
    (await Row(userId)).FreezeCurrent.Should().Be(1);
    var award = (await Awards(userId)).First();
    award.WeekStart.Should().Be(WeeksAgo(2));
    award.Amount.Should().Be(1);
    award.Outcome.Should().Be((byte)FreezeWeekOutcome.Earned);
  }

  [SkippableFact]
  public async Task Week_DoneAndVacation_Earns()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Vacation, Vacation, Done);

    (await Svc().EvaluateWeeks(userId, 4)).Get().Credited.Should().Be(1);
  }

  [SkippableTheory]
  [InlineData(HabitCheckStatusData.Skipped)]
  [InlineData(HabitCheckStatusData.Frozen)]
  [InlineData(HabitCheckStatusData.Missed)]
  public async Task Week_OneSkipFrozenOrMissed_EarnsNothing(HabitCheckStatusData bad)
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done, bad, Done);

    (await Svc().EvaluateWeeks(userId, 4)).Get().Credited.Should().Be(0);
    var award = (await Awards(userId)).First();
    award.Outcome.Should().Be((byte)FreezeWeekOutcome.NotPerfect);
    award.Amount.Should().Be(0);
  }

  [SkippableTheory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task Week_EmptyOrVacationOnly_EarnsNothing(bool vacationOnly)
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    if (vacationOnly) await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Vacation, Vacation);

    (await Svc().EvaluateWeeks(userId, 4)).Get().Credited.Should().Be(0);
    (await Awards(userId)).First().Outcome.Should().Be((byte)FreezeWeekOutcome.NotPerfect);
    (await Row(userId)).LastEvaluatedWeek.Should().Be(WeeksAgo(1), "both ended weeks are final");
  }

  [SkippableFact]
  public async Task Week_Pending_DefersWithoutARowOrCursorMove()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, HabitCheckStatusData.Pending);

    var run = (await Svc().EvaluateWeeks(userId, 4)).Get();

    run.Should().Be(new FreezeRunResult(0, 0, true, false));
    (await Awards(userId)).Should().BeEmpty();
    (await Row(userId)).LastEvaluatedWeek.Should().BeNull();
  }

  [SkippableFact]
  public async Task Week_DeletedHabitMiss_Disqualifies()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done, Done);
    await SeedWeek(await SeedHabit(userId, deleted: true), WeeksAgo(2), HabitCheckStatusData.Missed);

    (await Svc().EvaluateWeeks(userId, 4)).Get().Credited.Should().Be(0);
  }

  // A purchase mid-week earns from the next full Sunday; earlier perfect weeks never count.
  [SkippableFact]
  public async Task Week_MidweekEnrollment_WaitsForNextSunday()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro");
    var habit = await SeedHabit(userId);
    await SeedWeek(habit, WeeksAgo(1), Done, Done, Done, Done, Done, Done, Done);

    (await Svc().OnPaidPurchase(userId)).Get().Balance.Should().Be(3);
    (await Svc().Spend(userId, Today.AddDays(-10))).Get().Should().BeTrue();
    var run = (await Svc().EvaluateWeeks(userId, 4)).Get();

    run.Credited.Should().Be(0);
    (await Awards(userId)).Should().BeEmpty();
    (await Row(userId)).EarningStartsOn.Should().Be(WeeksAgo(-1));
  }

  // At cap the week is recorded with 0, so spending later can't cash that week in.
  [SkippableFact]
  public async Task Week_AtCapThenSpend_CannotCashInTheWeek()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser(balance: 3);
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done);

    (await Svc().EvaluateWeeks(userId, 4)).Get().Credited.Should().Be(0);
    (await Svc().Spend(userId, Today.AddDays(-1))).Get().Should().BeTrue();
    (await Svc().EvaluateWeeks(userId, 4)).Get().Credited.Should().Be(0);

    (await Row(userId)).FreezeCurrent.Should().Be(2, "no add-then-clamp and no later cash-in");
    var award = (await Awards(userId)).First();
    award.Outcome.Should().Be((byte)FreezeWeekOutcome.AtCap);
    award.Amount.Should().Be(0);
  }

  // ---------------------------------------------------------------------------
  // Worker
  // ---------------------------------------------------------------------------

  // Five perfect weeks waiting: four this tick, the rest the next, oldest first.
  [SkippableFact]
  public async Task Worker_FiveWeekBacklog_FourPerTickOldestFirst()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("ultimate", freezes: 0, claimed: 5, earning: WeeksAgo(6));
    var habit = await SeedHabit(userId);
    for (var n = 6; n >= 2; n--) await SeedWeek(habit, WeeksAgo(n), Done, Done);

    var first = (await Svc().EvaluateWeeks(userId, FreezeWeeklyHostedService.WeeksPerTick)).Get();
    first.Should().Be(new FreezeRunResult(4, 4, false, true));
    (await Row(userId)).LastEvaluatedWeek.Should().Be(WeeksAgo(3));

    var second = (await Svc().EvaluateWeeks(userId, FreezeWeeklyHostedService.WeeksPerTick)).Get();
    second.Credited.Should().Be(1);
    (await Row(userId)).FreezeCurrent.Should().Be(5);
    (await Awards(userId)).Select(a => a.WeekStart).Should().BeInAscendingOrder().And.HaveCount(6);
  }

  // The worker pages through every user (more than one page), including users without habits.
  [SkippableFact]
  public async Task Worker_PagesThroughEveryUser()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var total = FreezeWeeklyHostedService.PageSize + 5;
    for (var i = 0; i < total; i++)
      _db.Users.Add(new UserData { Id = $"page-{i:D4}", Username = $"page-{i:D4}", Email = $"page-{i}@test.local" });
    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();
    var paid = await SeedUser("pro");

    var provider = new ServiceCollection()
      .AddScoped<IFreezeCapService>(_ => Svc())
      .AddScoped<IProtectionRepository>(_ => new ProtectionRepository(Ctx(), NullLogger<ProtectionRepository>.Instance))
      .BuildServiceProvider();
    var summary = (await FreezeWeeklyHostedService.RunOnce(provider, NullLogger.Instance)).Get();

    summary.Users.Should().Be(total + 1);
    summary.Failures.Should().Be(0);
    (await _db.UserProtections.CountAsync()).Should().Be(total + 1);
    (await Row(paid)).FreezeCurrent.Should().Be(3, "the rollout grant reaches paid users without habits");
  }

  // ---------------------------------------------------------------------------
  // Races on real Postgres (separate contexts, as separate pods would have)
  // ---------------------------------------------------------------------------

  [SkippableFact]
  public async Task ConcurrentFirstGrant_GrantsOnceWithOneRowAndOneNotice()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro");

    var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Svc().Reconcile(userId)));

    results.Should().AllSatisfy(r => r.Get().Balance.Should().Be(3));
    (await _db.UserProtections.CountAsync(x => x.UserId == userId)).Should().Be(1);
    (await Row(userId)).FreezeCurrent.Should().Be(3);
    (await Notices(userId)).Should().Be(1);
  }

  [SkippableFact]
  public async Task ConcurrentWeekAward_CreditsOnce()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done);

    var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Svc().EvaluateWeeks(userId, 4)));

    runs.Sum(r => r.Get().Credited).Should().Be(1);
    (await Row(userId)).FreezeCurrent.Should().Be(1);
    (await Awards(userId)).Count(a => a.WeekStart == WeeksAgo(2)).Should().Be(1);
  }

  [SkippableFact]
  public async Task SameDateTwoChecks_DebitOnce()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser(balance: 2);
    var date = Today.AddDays(-1);

    var spends = await Task.WhenAll(Svc().Spend(userId, date), Svc().Spend(userId, date));

    spends.Should().AllSatisfy(s => s.Get().Should().BeTrue());
    (await Row(userId)).FreezeCurrent.Should().Be(1);
    (await _db.FreezeConsumptions.CountAsync(x => x.UserId == userId)).Should().Be(1);
  }

  [SkippableFact]
  public async Task TwoDatesOneFreeze_OnlyOneProtected()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser(balance: 1);

    var spends = await Task.WhenAll(Svc().Spend(userId, Today.AddDays(-1)), Svc().Spend(userId, Today.AddDays(-2)));

    spends.Count(s => s.Get()).Should().Be(1);
    (await Row(userId)).FreezeCurrent.Should().Be(0);
  }

  // Whichever wins, a lapsed user ends at 0 and nothing reports above the cap.
  [SkippableFact]
  public async Task DowngradeRacingAward_NeverLeavesABalance()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await EarningUser();
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done);

    await using var c = Ctx();
    var lapse = c.UserSubscriptions.Where(x => x.UserId == userId)
      .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, (int)SubscriptionStatus.Cancelled));
    var award = Svc().EvaluateWeeks(userId, 4);
    await Task.WhenAll(lapse, award);

    (await Svc().Reconcile(userId)).Get().Should().Be(new FreezeBalance(0, 0, FreezePolicies.StarterWeeklyV1));
    (await Row(userId)).FreezeCurrent.Should().Be(0);
  }

  // The zero-balance shortcut must not skip the starter grant: grant 3, then spend 1.
  [SkippableFact]
  public async Task MissingBalancePreSpend_GrantsThenSpends()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro");

    (await Svc().Spend(userId, Today.AddDays(-1))).Get().Should().BeTrue();

    var row = await Row(userId);
    row.FreezeCurrent.Should().Be(2);
    row.StarterAllowanceClaimed.Should().Be(3);
  }

  // ---------------------------------------------------------------------------
  // API
  // ---------------------------------------------------------------------------

  // Repeat reads never regrant (even after a spend) or post the notice twice.
  [SkippableFact]
  public async Task GetBalance_RepeatReads_NeverRegrantOrDuplicateNotice()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("ultimate");

    async Task<ProtectionController.ProtectionBalanceRes> Read() =>
      (ProtectionController.ProtectionBalanceRes)((OkObjectResult)(await Controller(Svc(), userId).GetBalance(userId))
        .Result!).Value!;

    (await Read()).Should().Be(new ProtectionController.ProtectionBalanceRes(userId, 5, 5, "starter-weekly-v1"));
    (await Svc().Spend(userId, Today.AddDays(-1))).Get().Should().BeTrue();
    (await Read()).Should().Be(new ProtectionController.ProtectionBalanceRes(userId, 4, 5, "starter-weekly-v1"));
    (await Read()).Balance.Should().Be(4);
    (await Notices(userId)).Should().Be(1);
  }

  // ---------------------------------------------------------------------------
  // Perfect week (Today screen): same rule as the weekly job
  // ---------------------------------------------------------------------------

  private PerfectWeekService PerfectWeek()
  {
    var db = Ctx();
    return new PerfectWeekService(new ProtectionRepository(db, NullLogger<ProtectionRepository>.Instance),
      new CheckRepository(db, NullLogger<CheckRepository>.Instance),
      new ConfigurationRepository(db, NullLogger<ConfigurationRepository>.Instance),
      new SubscriptionService(new SubscriptionRepository(db, NullLogger<SubscriptionRepository>.Instance), Checks.Plans),
      Svc());
  }

  // Wednesday 25 Nov 2026, noon UTC: the week is Sun 22 – Sat 28.
  private static readonly DateTime Wednesday = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);
  private static readonly DateOnly Sunday22 = new(2026, 11, 22);

  [SkippableFact]
  public async Task PerfectWeek_DoneVacationThenOpenToday_IsPendingWithRestAfter()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro", freezes: 1, claimed: 3, earning: new DateOnly(2026, 11, 15));
    await SeedWeek(await SeedHabit(userId), Sunday22, Done, Vacation, Done, HabitCheckStatusData.Pending);

    var w = (await PerfectWeek().Get(userId, Wednesday)).Get();

    w.WeekStart.Should().Be(Sunday22);
    w.Today.Should().Be(new DateOnly(2026, 11, 25));
    w.Days.Select(d => d.State).Should().Equal(PerfectDayState.Perfect, PerfectDayState.Perfect,
      PerfectDayState.Perfect, PerfectDayState.Pending, PerfectDayState.Rest, PerfectDayState.Rest,
      PerfectDayState.Rest);
    w.Week.Should().Be(PerfectDayState.Pending);
    w.Eligible.Should().BeTrue();
    w.EarnsThisWeek.Should().BeTrue();
    w.Balance.Should().Be(new FreezeBalance(1, 3, FreezePolicies.StarterWeeklyV1));
  }

  // A miss on a deleted habit already fails the week, even while today is still open.
  [SkippableFact]
  public async Task PerfectWeek_DeletedHabitMiss_FailsWeekWhileTodayOpen()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro", freezes: 0, claimed: 3, earning: new DateOnly(2026, 11, 15));
    await SeedWeek(await SeedHabit(userId), Sunday22, Done, Done, Done, HabitCheckStatusData.Pending);
    await SeedWeek(await SeedHabit(userId, deleted: true), Sunday22, Done, HabitCheckStatusData.Missed);

    var w = (await PerfectWeek().Get(userId, Wednesday)).Get();

    w.Days[1].State.Should().Be(PerfectDayState.NotPerfect);
    w.Days[3].State.Should().Be(PerfectDayState.Pending);
    w.Week.Should().Be(PerfectDayState.NotPerfect);
  }

  // Vacation-only days look fine one by one, but a week without a Done earns nothing.
  [SkippableFact]
  public async Task PerfectWeek_VacationOnlyFinishedWeek_IsNotPerfect()
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser("pro", freezes: 0, claimed: 3, earning: new DateOnly(2026, 11, 15));
    await SeedWeek(await SeedHabit(userId), Sunday22, Vacation, Vacation);

    var w = (await PerfectWeek().Get(userId, new DateTime(2026, 11, 28, 23, 0, 0, DateTimeKind.Utc))).Get();

    w.Days[0].State.Should().Be(PerfectDayState.Perfect);
    w.Week.Should().Be(PerfectDayState.NotPerfect);
  }

  // Free users see the week but can't earn; a paid user whose earning starts next week can't either.
  [SkippableTheory]
  [InlineData("free", false, false)]
  [InlineData("pro", true, false)]
  public async Task PerfectWeek_EligibilityAndEarningStart(string tier, bool eligible, bool earns)
  {
    Skip.If(_conn == null, SkipReason);
    await Activate();
    var userId = await SeedUser(tier, freezes: 0, claimed: tier == "pro" ? 3 : 0,
      earning: tier == "pro" ? new DateOnly(2026, 11, 29) : null);

    var w = (await PerfectWeek().Get(userId, Wednesday)).Get();

    w.Eligible.Should().Be(eligible);
    w.EarnsThisWeek.Should().Be(earns);
    w.Days.Should().OnlyContain(d => d.State == PerfectDayState.Rest);
  }

  // Bridge release: without the marker everything stays legacy (base cap, no grant, no earning).
  [SkippableFact]
  public async Task Bridge_NoMarker_KeepsLegacyBehaviour()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = await SeedUser("pro", freezes: 7, earning: WeeksAgo(2));
    await SeedWeek(await SeedHabit(userId), WeeksAgo(2), Done, Done);

    (await Svc().Reconcile(userId)).Get().Should().Be(new FreezeBalance(7, LegacyBase));
    (await Svc().EvaluateWeeks(userId, 4)).Get().Credited.Should().Be(0);
    (await Svc().PolicyActive()).Get().Should().BeFalse();
    var row = await Row(userId);
    row.FreezeCurrent.Should().Be(7);
    row.StarterAllowanceClaimed.Should().Be(0);
    (await Awards(userId)).Should().BeEmpty();
    (await Notices(userId)).Should().Be(0);
  }

  // Old clients keep every key; freezeBase and freezePolicy change together.
  [Theory]
  [InlineData(null, 0, 14, 30)]
  [InlineData("starter-weekly-v1", 0, 3, 5)]
  public void Plans_KeepOldKeys_AndReportCapWithPolicy(string? policy, int free, int pro, int ultimate)
  {
    var json = JsonSerializer.Serialize(Checks.ShippedOptions.ToPlansRes(policy),
      new JsonSerializerOptions(JsonSerializerDefaults.Web));
    var plans = JsonDocument.Parse(json).RootElement.EnumerateArray().ToDictionary(
      p => p.GetProperty("key").GetString()!, p => p);

    foreach (var p in plans.Values)
      foreach (var key in new[]
               {
                 "key", "priceCents", "currency", "habitsMax", "habitsUnlimited", "skipsMonthly",
                 "vacationWindowsYearly", "freezeBase", "vacationMaxDays", "freezePolicy"
               })
        p.TryGetProperty(key, out _).Should().BeTrue($"plan {p} keeps {key}");

    plans["free"].GetProperty("freezeBase").GetInt32().Should().Be(free);
    plans["pro"].GetProperty("freezeBase").GetInt32().Should().Be(pro);
    plans["ultimate"].GetProperty("freezeBase").GetInt32().Should().Be(ultimate);
    plans["pro"].GetProperty("freezePolicy").ValueKind.Should()
      .Be(policy == null ? JsonValueKind.Null : JsonValueKind.String);
  }
}
