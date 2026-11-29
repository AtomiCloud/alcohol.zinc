using CSharp_Result;
using Domain.Check;
using Domain.Configuration;
using Domain.Subscription;

namespace Domain.Protection;

// The caller's current Sunday–Saturday week for the Today screen, judged by StarterWeeklyRules so
// the app never disagrees with the weekly freeze job.
public class PerfectWeekService(
  IProtectionRepository protectionRepo,
  ICheckRepository checkRepo,
  IConfigurationRepository configRepo,
  ISubscriptionService subscriptions,
  IFreezeCapService freezes
) : IPerfectWeekService
{
  public async Task<Result<PerfectWeek>> Get(string userId, DateTime nowUtc)
  {
    var cfg = await configRepo.GetByUserId(userId).NullToError(userId);
    if (cfg.IsFailure()) return cfg.FailureOrDefault();
    var today = CheckWindow.LocalDate(nowUtc, CheckWindow.Resolve(cfg.Get().Principal.Record.Timezone));
    var start = StarterWeeklyRules.WeekStart(today);
    var end = start.AddDays(6);

    var counts = await protectionRepo.CountDays(userId, start, end);
    if (counts.IsFailure()) return counts.FailureOrDefault();
    var habits = await checkRepo.ListSchedulableHabits(userId, null);
    if (habits.IsFailure()) return habits.FailureOrDefault();
    var tier = await subscriptions.GetUserTier(userId);
    if (tier.IsFailure()) return tier.FailureOrDefault();
    // Reading the balance reconciles it, as GET Protection does.
    var balance = await freezes.Reconcile(userId);
    if (balance.IsFailure()) return balance.FailureOrDefault();
    var protection = await protectionRepo.GetProtection(userId);
    if (protection.IsFailure()) return protection.FailureOrDefault();

    var byDate = counts.Get().GroupBy(c => c.Date).ToDictionary(g => g.Key, g => g.ToList());
    var days = Enumerable.Range(0, 7).Select(i => start.AddDays(i)).Select(d => new PerfectWeekDay(d,
        StarterWeeklyRules.Day(byDate.GetValueOrDefault(d) ?? [],
          d >= today && habits.Get().Any(h => h.IsScheduledOn(d)))))
      .ToList();
    var done = counts.Get().Where(c => c.Status == CheckStatus.Done).Sum(c => c.Count);
    var eligible = tier.Get() != SubscriptionService.FreeTier;
    var earns = eligible && balance.Get().Policy != null &&
                protection.Get()?.Record.EarningStartsOn is { } from && from <= start;
    return new PerfectWeek(start, today, days, StarterWeeklyRules.Week(days, done), eligible, earns, balance.Get());
  }
}
