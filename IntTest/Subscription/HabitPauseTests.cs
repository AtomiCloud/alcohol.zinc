using App.Error;
using App.Error.V1;
using App.Modules.Configurations.Data;
using App.Modules.Entitlement;
using App.Modules.Habit.Data;
using App.Modules.HabitExecution.Data;
using App.Modules.HabitVersion.Data;
using App.Modules.Proof.Data;
using App.Modules.Protection;
using App.Modules.Subscription;
using App.Modules.Subscription.Data;
using App.Modules.Users.Data;
using App.Modules.Vacation;
using App.Modules.Vacation.Data;
using App.StartUp.Database;
using App.StartUp.Options;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Allowance;
using Domain.Exceptions;
using Domain.Habit;
using Domain.Protection;
using Domain.Subscription;
using IntTest.Check;
using IntTest.Notification;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Subscription;

// Habits over the plan's limit are paused when the plan drops. The shipped plans, with Free held at
// 2 habits so the scenarios stay small whatever the shipped Free limit is.
// Real services and repositories over Postgres (PENALTY_TEST_DB).
public class HabitPauseTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed habit pause tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(HabitPauseTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  private static readonly DateTime Now = DateTime.UtcNow;
  private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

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

  // The list order (SortOrder) runs against the age, so "oldest" can't pass by list position.
  [SkippableFact]
  public async Task CancelLands_PausesHabitsOverTheFreeLimit_KeepingTheOldest_AndRemovesTheirChecks()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var (h1, _, h3, h4) = (await SeedHabit(user, 1, 3), await SeedHabit(user, 2, 2),
      await SeedHabit(user, 3, 1), await SeedHabit(user, 4, 0));
    await SeedSub(user, "pro", Now.AddMinutes(-1), cancel: true);
    await Checks.Service(_db).OpenUpcoming(Now);
    (await OpenChecks(h3)).Should().BeGreaterThan(0, "control: the habit had open checks");

    (await Management().ProcessRenewals(Now, 10)).IsSuccess().Should().BeTrue();

    (await PausedIds(user)).Should().BeEquivalentTo([h3, h4], "the 2 oldest stay on Free");
    (await _db.SubscriptionEvents.AsNoTracking().Where(e => e.UserId == user).Select(e => e.Type).ToListAsync())
      .Should().Equal(SubscriptionEventTypes.Cancelled);
    (await OpenChecks(h3)).Should().Be(0);
    (await OpenChecks(h4)).Should().Be(0);
    (await OpenChecks(h1)).Should().BeGreaterThan(0);
    (await new HabitRepository(_db, NullLogger<HabitRepository>.Instance).CountHabitsForUser(user)).Get()
      .Should().Be(2, "paused habits don't count toward the limit");

    await Checks.Service(_db).OpenUpcoming(Now);
    (await OpenChecks(h4)).Should().Be(0, "the scheduler opens no checks for a paused habit");
  }

  // Challenge habits use challenge slots: a plan drop never pauses them or counts them.
  [SkippableFact]
  public async Task CancelLands_NeverPausesAChallengeHabit()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var challengeHabit = await SeedHabit(user, 0);
    await _db.Habits.Where(h => h.Id == challengeHabit)
      .ExecuteUpdateAsync(s => s.SetProperty(h => h.ChallengeId, Guid.NewGuid()));
    var (h1, h2, h3) = (await SeedHabit(user, 1), await SeedHabit(user, 2), await SeedHabit(user, 3));
    await SeedSub(user, "pro", Now.AddMinutes(-1), cancel: true);

    (await Management().ProcessRenewals(Now, 10)).IsSuccess().Should().BeTrue();

    (await PausedIds(user)).Should().BeEquivalentTo([h3],
      "the oldest challenge habit takes no personal place: the 2 oldest personal habits stay");
    (await Pause().Pause(user, challengeHabit)).FailureOrDefault().Should()
      .BeOfType<Domain.Challenge.ChallengeException>("leaving the challenge is the way out");
    _ = (h1, h2);
  }

  [SkippableFact]
  public async Task SavedChoice_IsKeptWhenTheCancelLands_ThenCleared()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var (h1, h2, h3, h4) = (await SeedHabit(user, 1), await SeedHabit(user, 2),
      await SeedHabit(user, 3), await SeedHabit(user, 4));
    var sub = await SeedSub(user, "pro", Now.AddDays(5), cancel: true);

    var tooMany = await Pause().SaveKeep(user, [h2, h3, h4]);
    tooMany.FailureOrDefault().Should().BeOfType<InvalidRequestException>("Free keeps 2");
    var notLive = await Pause().SaveKeep(user, [h4, Guid.NewGuid()]);
    notLive.FailureOrDefault().Should().BeOfType<InvalidRequestException>();
    (await Pause().SaveKeep(user, [h4, h3])).Get().Should().Equal(h4, h3);

    // The period ends.
    await _db.UserSubscriptions.Where(s => s.Id == sub).ExecuteUpdateAsync(s => s
      .SetProperty(x => x.PeriodEnd, Now.AddMinutes(-1)));
    (await Management().ProcessRenewals(Now, 10)).IsSuccess().Should().BeTrue();

    (await PausedIds(user)).Should().BeEquivalentTo([h1, h2], "the saved choice wins over the oldest");
    (await _db.UserSubscriptions.AsNoTracking().SingleAsync(s => s.Id == sub)).KeepHabitIds
      .Should().BeNull("the choice is used up");
  }

  // A saved choice of fewer habits than the limit is filled with the oldest of the rest.
  [SkippableFact]
  public async Task SavedChoiceOfOne_IsFilledWithTheOldest()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var (h1, h2, h3) = (await SeedHabit(user, 1), await SeedHabit(user, 2), await SeedHabit(user, 3));
    await SeedSub(user, "pro", Now.AddDays(5), cancel: true);
    await Pause().SaveKeep(user, [h3]);

    var preview = (await Pause().Preview(user, "free")).Get();

    preview.HabitsMax.Should().Be(2);
    preview.Habits.Select(h => (h.HabitId, h.Keep)).Should().Equal((h1, true), (h2, false), (h3, true));
  }

  [SkippableFact]
  public async Task SaveKeep_WithNothingScheduled_IsRefused()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var h1 = await SeedHabit(user, 1);
    await SeedSub(user, "pro", Now.AddDays(5), cancel: false);

    (await Pause().SaveKeep(user, [h1])).FailureOrDefault().Should().BeOfType<InvalidRequestException>();
  }

  [SkippableFact]
  public async Task Preview_DefaultsToTheOldest_WithTheStreakLostAndSuspendedStrava()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var h1 = await SeedHabit(user, 1, 2);
    var h2 = await SeedHabit(user, 2, 1);
    var h3 = await SeedHabit(user, 3, 0);
    await SeedCompleted(h3, Today.AddDays(-3), Today.AddDays(-2), Today.AddDays(-1));
    _db.ProofBindings.Add(new ProofBindingData { HabitId = h1, PluginKey = "strava", PluginVersion = 1, Settings = "{}" });
    await _db.SaveChangesAsync();
    await SeedSub(user, "pro", Now.AddDays(5), cancel: false);

    var free = (await Pause().Preview(user, "free")).Get();
    free.Habits.Select(h => (h.HabitId, h.Keep, h.CurrentStreak, h.SuspendedProof)).Should().Equal(
      (h1, true, 0, "strava"), (h2, true, 0, null), (h3, false, 3, null));

    var ultimate = (await Pause().Preview(user, "ultimate")).Get();
    ultimate.Habits.Should().OnlyContain(h => h.Keep && h.SuspendedProof == null);
    (await Pause().Preview(user, "gold")).FailureOrDefault().Should().BeOfType<InvalidSubscriptionTierException>();
  }

  [SkippableFact]
  public async Task Pause_EndsTheStreak_ResumeIsRefusedOverTheLimit_AndAllowedAfterAnUpgrade()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    var a = await SeedHabit(user, 1);
    await SeedHabit(user, 2);
    await SeedCompleted(a, Today.AddDays(-3), Today.AddDays(-2), Today.AddDays(-1));
    (await Streak(a)).CurrentStreak.Should().Be(3, "control");

    (await Pause().Pause(user, a, Now)).Get()!.Record.Paused.Should().BeTrue();
    await SeedHabit(user, 3); // the free slot is used

    var refused = await Pause().Resume(user, a);
    var tier = refused.FailureOrDefault().Should().BeOfType<DomainProblemException>().Subject.Problem
      .Should().BeOfType<TierInsufficient>().Subject;
    tier.LimitKey.Should().Be(EntitlementKeys.HabitsMax);
    (await PausedIds(user)).Should().Equal(a);

    await Checks.SeedPlan(_db, user, "pro");
    (await Pause().Resume(user, a)).Get()!.Record.Paused.Should().BeFalse();
    (await PausedIds(user)).Should().BeEmpty();
    var streak = await Streak(a);
    streak.CurrentStreak.Should().Be(0, "pausing ended the streak");
    streak.MaxStreak.Should().Be(3, "the best streak is history and stays");
  }

  // ---- harness ----

  private static readonly ISubscriptionPlanProvider Plans = new SubscriptionPlanProvider(
    new StaticOptionsMonitor<SubscriptionOption>(new SubscriptionOption
    {
      RenewalEnabled = Checks.ShippedOptions.RenewalEnabled,
      GracePeriodDays = Checks.ShippedOptions.GracePeriodDays,
      Tiers = Checks.ShippedOptions.Tiers.ToDictionary(t => t.Key, t =>
      {
        var tier = System.Text.Json.JsonSerializer.Deserialize<SubscriptionTierOption>(
          System.Text.Json.JsonSerializer.Serialize(t.Value))!;
        if (t.Key == "free") tier.HabitsMax = 2;
        return tier;
      }),
    }), new StaticOptionsMonitor<StakeOption>(new StakeOption { Enabled = true }));

  private SubscriptionRepository Subs() => new(_db, NullLogger<SubscriptionRepository>.Instance);

  private EntitlementService Entitlement() => new(new SubscriptionService(Subs(), Plans),
    new HabitRepository(_db, NullLogger<HabitRepository>.Instance), new FreezePolicy(), Plans);

  private HabitPauseService Pause() => new(
    new HabitRepository(_db, NullLogger<HabitRepository>.Instance), Subs(), Plans, Entitlement(),
    Checks.Setup(_db), new ProofBindingRepository(_db, NullLogger<ProofBindingRepository>.Instance),
    new StreakService(new StreakRepository(_db, NullLogger<StreakRepository>.Instance)), new UtcToday(),
    Checks.Service(_db), NullLogger<HabitPauseService>.Instance);

  private SubscriptionManagementService Management() => new(Subs(), Plans, null!, new NoopEmailNotifier(),
    new SubscriptionEffects(Checks.FreezeCap(_db, new SubscriptionService(Subs(), Plans)),
      new VacationService(new VacationRepository(_db, NullLogger<VacationRepository>.Instance), new UtcToday(),
        Entitlement()),
      Pause(), new SubscriptionEventRepository(_db, NullLogger<SubscriptionEventRepository>.Instance),
      NullLogger<SubscriptionEffects>.Instance),
    new SubscriptionCheckoutRepository(_db, NullLogger<SubscriptionCheckoutRepository>.Instance),
    NullLogger<SubscriptionManagementService>.Instance);

  private async Task<HabitStreakStatus> Streak(Guid habitId) =>
    (await new StreakService(new StreakRepository(_db, NullLogger<StreakRepository>.Instance))
      .GetStatusForHabit("unused", habitId, "UTC", Every, Now)).Get();

  private Task<List<Guid>> PausedIds(string user) =>
    _db.Habits.AsNoTracking().Where(h => h.UserId == user && h.Paused).Select(h => h.Id).ToListAsync();

  private Task<int> OpenChecks(Guid habitId) =>
    _db.HabitChecks.AsNoTracking().CountAsync(c => c.HabitId == habitId);

  private static readonly string[] Every =
    ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

  private async Task<string> SeedUser()
  {
    var userId = $"user-{Guid.NewGuid():N}";
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    _db.Configurations.Add(new ConfigurationData { UserId = userId, Timezone = "UTC" });
    await _db.SaveChangesAsync();
    return userId;
  }

  // An enabled habit due every day, without a stake; a higher ageRank is a newer habit.
  private async Task<Guid> SeedHabit(string userId, int ageRank, int sortOrder = 0)
  {
    var habitId = Guid.NewGuid();
    _db.Habits.Add(new HabitData
    {
      Id = habitId, UserId = userId, Version = 1, Enabled = true, SortOrder = sortOrder,
      CreatedAt = Now.AddDays(-100 + ageRank)
    });
    _db.HabitVersions.Add(new HabitVersionData
    {
      HabitId = habitId, CharityId = null, Version = 1, Task = $"Habit {ageRank}", DaysOfWeek = Every,
      Timezone = "UTC", StakeCents = 0, StakeCurrency = "USD", RatioBasisPoints = 10000
    });
    await _db.SaveChangesAsync();
    return habitId;
  }

  private async Task SeedCompleted(Guid habitId, params DateOnly[] days)
  {
    var versionId = await _db.HabitVersions.Where(v => v.HabitId == habitId).Select(v => v.Id).SingleAsync();
    foreach (var d in days)
      _db.HabitExecutions.Add(new HabitExecutionData
      {
        HabitVersionId = versionId, Date = d, Status = HabitExecutionStatusData.Completed, PaymentProcessed = false
      });
    await _db.SaveChangesAsync();
  }

  private async Task<Guid> SeedSub(string userId, string tier, DateTime periodEnd, bool cancel)
  {
    var row = new UserSubscriptionData
    {
      UserId = userId, Tier = tier, Status = (int)SubscriptionStatus.Active,
      PeriodStart = periodEnd.AddMonths(-1), PeriodEnd = periodEnd, CancelAtPeriodEnd = cancel
    };
    _db.UserSubscriptions.Add(row);
    await _db.SaveChangesAsync();
    return row.Id;
  }

  private sealed class UtcToday : IAllowanceService
  {
    public Task<Result<UserMonthWindow>> GetUserMonthWindow(string userId, DateTime? utcNow = null)
      => throw new NotImplementedException();

    public Task<Result<(string Timezone, DateOnly Today)>> GetUserToday(string userId, DateTime? utcNow = null)
      => Task.FromResult<Result<(string, DateOnly)>>(("UTC", DateOnly.FromDateTime(utcNow ?? DateTime.UtcNow)));
  }
}
