using App.Modules.Check.Data;
using App.Modules.Entitlement;
using App.Modules.Habit.Data;
using App.Modules.Penalty.Data;
using App.Modules.Protection;
using App.Modules.Protection.Data;
using App.Modules.Subscription;
using App.Modules.Vacation.Data;
using App.StartUp.Database;
using App.StartUp.Options;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Check;
using Domain.Entitlement;
using Domain.Protection;
using Domain.Subscription;
using IntTest.Penalty;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Check;

// Builds the real CheckService over a real MainDbContext, with the charity penalty as its stake.
// The freeze cap is real too (FreezeCapService, EntitlementService, FreezePolicy, streaks);
// only the user's plan is stubbed.
public static class Checks
{
  // Freeze base cap unless a test sets one: high enough that the cap never cuts a balance.
  private const int NoCap = 1000;

  public static CheckService Service(MainDbContext db, params IStakeBinding[] extra)
    => Service(db, new FreezeBase(NoCap), extra);

  public static CheckService Service(MainDbContext db, ISubscriptionService plan, params IStakeBinding[] extra)
  {
    var repo = new CheckRepository(db, NullLogger<CheckRepository>.Instance);
    var vacations = new VacationRepository(db, NullLogger<VacationRepository>.Instance);
    IStakeBinding[] bindings =
    [
      new PenaltyStakeBinding(repo, new PenaltyRepository(db, NullLogger<PenaltyRepository>.Instance)),
      .. extra
    ];
    return new CheckService(repo, vacations, FreezeCap(db, plan), bindings, Settle,
      NullLogger<CheckService>.Instance);
  }

  // The default settings: Strava-bound habits settle 2 hours after local midnight.
  public static readonly ICheckSettlePolicy Settle = new SettleAfter(TimeSpan.FromHours(2));

  public sealed class SettleAfter(TimeSpan stravaWait) : ICheckSettlePolicy
  {
    public IReadOnlyDictionary<string, TimeSpan> SlowProofs { get; } =
      new Dictionary<string, TimeSpan> { ["strava"] = stravaWait };
  }

  public static FreezeCapService FreezeCap(MainDbContext db, ISubscriptionService plan)
  {
    var entitlement = new EntitlementService(plan, null!, new FreezePolicy(), null!);
    return new FreezeCapService(new ProtectionRepository(db, NullLogger<ProtectionRepository>.Instance),
      new StreakRepository(db, NullLogger<StreakRepository>.Instance), entitlement, Plans);
  }

  // The plans as shipped in App/Config/settings.yaml (free/pro/ultimate, starter freezes 0/3/5).
  public static readonly SubscriptionOption ShippedOptions = LoadShipped();

  public static readonly ISubscriptionPlanProvider Plans =
    new SubscriptionPlanProvider(new StaticOptionsMonitor<SubscriptionOption>(ShippedOptions));

  private static SubscriptionOption LoadShipped()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "App", "Config", "settings.yaml")))
      dir = dir.Parent;
    var opt = new SubscriptionOption();
    new ConfigurationBuilder()
      .AddYamlFile(Path.Combine(dir!.FullName, "App", "Config", "settings.yaml"), optional: false)
      .Build()
      .GetSection(SubscriptionOption.Key)
      .Bind(opt);
    return opt;
  }

  // Limits no test reaches, for tests about something else.
  public static readonly Quota AnyHabits = new("test", EntitlementKeys.HabitsMax, int.MaxValue);

  public static readonly SkipQuota AnySkips =
    new(new Quota("test", EntitlementKeys.SkipsMonthly, int.MaxValue), DateOnly.MinValue, DateOnly.MaxValue);

  public static Evidence Manual(DateTime occurredAtUtc, string? externalId = null) => new()
  {
    ProofKey = CheckService.ManualProof,
    ExternalId = externalId ?? Guid.NewGuid().ToString(),
    Verdict = EvidenceVerdict.Passed,
    OccurredAtUtc = occurredAtUtc
  };

  // A plan whose only limit is its base freeze cap.
  public sealed class FreezeBase(int baseCap) : ISubscriptionService
  {
    public Task<Result<string>> GetUserTier(string userId) => Task.FromResult<Result<string>>("plus");

    public Task<Result<int>> GetLimitForTier(string tier, string key)
      => Task.FromResult<Result<int>>(key == EntitlementKeys.FreezeBase
        ? baseCap
        : throw new InvalidOperationException($"unexpected limit {key}"));
  }
}
