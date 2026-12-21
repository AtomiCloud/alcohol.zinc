using CSharp_Result;
using Domain.Allowance;
using Domain.Check;
using Domain.Entitlement;
using Domain.Exceptions;
using Domain.Proof;
using Domain.Subscription;
using Microsoft.Extensions.Logging;

namespace Domain.Habit;

// A live habit on a plan drop. Keep: it stays active; otherwise it is paused and loses CurrentStreak.
// SuspendedProof: its bound proof the new plan doesn't run (it falls back to Check in), else null.
public record DowngradeHabit(Guid HabitId, string Task, bool Keep, int CurrentStreak, string? SuspendedProof);

public record DowngradePreview(string Tier, int HabitsMax, List<DowngradeHabit> Habits);

// A paused habit keeps its setup and history, gets no checks and doesn't count toward the plan's
// habit limit. Pausing ends its streak. It can be resumed while the plan has room.
public interface IHabitPauseService
{
  // What dropping to tier does to the user's live habits, oldest first: which fit its limit (the
  // saved choice, then the oldest), the streak each paused one loses and the proofs it suspends.
  Task<Result<DowngradePreview>> Preview(string userId, string tier);

  // Saves which habits stay active when the scheduled downgrade or cancel lands.
  Task<Result<List<Guid>>> SaveKeep(string userId, IReadOnlyList<Guid> habitIds);

  // After the plan dropped: pauses the live habits beyond its limit, keeping the saved choice and
  // then the oldest. Clears the saved choice. Returns how many were paused.
  Task<Result<int>> FitToPlan(string userId, DateTime? nowUtc = null);

  // Null when the habit isn't the user's.
  Task<Result<HabitPrincipal?>> Pause(string userId, Guid habitId, DateTime? nowUtc = null);

  // Refused (TierInsufficient) when the plan's limit is already reached. Null when not the user's.
  Task<Result<HabitPrincipal?>> Resume(string userId, Guid habitId);
}

public class HabitPauseService(
  IHabitRepository habits,
  ISubscriptionRepository subscriptions,
  ISubscriptionPlanProvider plans,
  IEntitlementService entitlement,
  IEffectiveSetup setup,
  IProofBindingRepository proofBindings,
  IStreakService streaks,
  IAllowanceService allowance,
  ICheckService checks,
  ILogger<HabitPauseService> logger
) : IHabitPauseService
{
  // Habits read per user; far above any plan's limit.
  private const int MaxHabits = 1000;

  public async Task<Result<DowngradePreview>> Preview(string userId, string tier)
  {
    var plan = plans.GetPlan(tier);
    if (plan.IsFailure()) return plan.FailureOrDefault();
    var quota = await entitlement.HabitQuotaFor(tier);
    if (quota.IsFailure()) return quota.FailureOrDefault();

    var (versions, live) = await this.Live(userId);
    var (timezone, _) = ((string, DateOnly))await allowance.GetUserToday(userId);
    var status = (Dictionary<Guid, HabitStreakStatus>)await streaks.GetStatusForHabits(timezone, versions);
    var bound = (Dictionary<Guid, string>)await proofBindings.ListPluginKeys(userId);
    var sub = (UserSubscriptionPrincipal?)await subscriptions.GetByUserId(userId);
    var kept = Kept(live, sub?.Record.KeepHabitIds, quota.Get().Limit);
    var task = versions.ToDictionary(v => v.HabitId, v => v.Record.Task);

    return new DowngradePreview(tier, quota.Get().Limit, live.Select(h => new DowngradeHabit(
        h.Id, task[h.Id], kept.Contains(h.Id), status[h.Id].CurrentStreak,
        bound.GetValueOrDefault(h.Id) is { } key && !setup.ProofRuns(plan.Get(), key) ? key : null))
      .ToList());
  }

  public async Task<Result<List<Guid>>> SaveKeep(string userId, IReadOnlyList<Guid> habitIds)
  {
    var sub = EffectiveSubscription.Resolve(
      (UserSubscriptionPrincipal?)await subscriptions.GetByUserId(userId), plans, DateTime.UtcNow);
    var target = sub?.Record.CancelAtPeriodEnd == true ? SubscriptionService.FreeTier : sub?.Record.NextTier;
    if (sub == null || target == null)
      return new InvalidRequestException("HabitIds", "No downgrade or cancel is scheduled");

    var quota = await entitlement.HabitQuotaFor(target);
    if (quota.IsFailure()) return quota.FailureOrDefault();

    var ids = habitIds.Distinct().ToList();
    var (_, live) = await this.Live(userId);
    var liveIds = live.Select(h => h.Id).ToHashSet();
    var unknown = ids.FirstOrDefault(id => !liveIds.Contains(id));
    if (unknown != Guid.Empty)
      return new InvalidRequestException("HabitIds", $"Habit {unknown} is not one of your active habits");
    if (ids.Count > quota.Get().Limit)
      return new InvalidRequestException("HabitIds",
        $"The {target} plan keeps at most {quota.Get().Limit} habits");

    return await subscriptions.SetKeepHabits(sub.Id, ids).Then(_ => ids, Errors.MapNone);
  }

  public async Task<Result<int>> FitToPlan(string userId, DateTime? nowUtc = null)
  {
    var quota = await entitlement.HabitQuota(userId);
    if (quota.IsFailure()) return quota.FailureOrDefault();

    var sub = (UserSubscriptionPrincipal?)await subscriptions.GetByUserId(userId);
    var (_, live) = await this.Live(userId);
    var kept = Kept(live, sub?.Record.KeepHabitIds, quota.Get().Limit);
    var pause = live.Where(h => !kept.Contains(h.Id)).Select(h => h.Id).ToList();

    var paused = pause.Count == 0 ? 0 : (int)await this.PauseAll(userId, pause, nowUtc ?? DateTime.UtcNow);
    if (sub?.Record.KeepHabitIds != null) await subscriptions.SetKeepHabits(sub.Id, null);
    if (paused > 0)
      logger.LogInformation("Paused {Count} habit(s) of {UserId} to fit the {Tier} plan's limit of {Limit}",
        paused, userId, quota.Get().Tier, quota.Get().Limit);
    return paused;
  }

  public async Task<Result<HabitPrincipal?>> Pause(string userId, Guid habitId, DateTime? nowUtc = null)
  {
    var habit = (HabitPrincipal?)await habits.GetHabit(habitId);
    if (habit == null || habit.UserId != userId) return (HabitPrincipal?)null;
    if (habit.Record.ChallengeId != null) return new Challenge.ChallengeException(Challenge.ChallengeError.HabitLocked);
    if (!habit.Record.Paused) await this.PauseAll(userId, [habitId], nowUtc ?? DateTime.UtcNow);
    return await habits.GetHabit(habitId);
  }

  public Task<Result<HabitPrincipal?>> Resume(string userId, Guid habitId) =>
    entitlement.HabitQuota(userId).ThenAwait(quota => habits.Resume(userId, habitId, quota));

  // Pauses, ends the streak on the user's today, and removes the habits' open checks, the same
  // way turning a habit off does.
  private async Task<Result<int>> PauseAll(string userId, List<Guid> habitIds, DateTime now)
  {
    var (_, today) = ((string, DateOnly))await allowance.GetUserToday(userId, now);
    var paused = await habits.Pause(userId, habitIds, today);
    if (paused.IsFailure()) return paused;
    var retimed = await checks.RetimePending(userId, habitIds, now);
    if (retimed.IsFailure())
      logger.LogError(retimed.FailureOrDefault(), "Removing checks of paused habits failed for {UserId}", userId);
    return paused;
  }

  // The user's live (not deleted, not paused) personal habits, oldest first, with their current
  // versions. Challenge habits use challenge slots: a plan drop never pauses them.
  private async Task<(List<HabitVersionPrincipal> Versions, List<HabitPrincipal> Live)> Live(string userId)
  {
    var versions = (List<HabitVersionPrincipal>)await habits.SearchHabits(
      new HabitSearch { UserId = userId, Limit = MaxHabits, Skip = 0 });
    var principals = (List<HabitPrincipal>)await habits.GetHabits(versions.Select(v => v.HabitId).ToList());
    var live = principals
      .Where(h => !h.Record.Paused && h.Record.ChallengeId == null)
      .OrderBy(h => h.Record.CreatedAt).ThenBy(h => h.Record.SortOrder).ThenBy(h => h.Id)
      .ToList();
    var liveIds = live.Select(h => h.Id).ToHashSet();
    return (versions.Where(v => liveIds.Contains(v.HabitId)).ToList(), live);
  }

  // The saved choice first (only habits still live), then the oldest, up to the limit.
  private static HashSet<Guid> Kept(List<HabitPrincipal> oldestFirst, IReadOnlyList<Guid>? saved, int limit)
  {
    var live = oldestFirst.Select(h => h.Id).ToList();
    var liveSet = live.ToHashSet();
    return (saved ?? []).Where(liveSet.Contains).Concat(live).Distinct().Take(limit).ToHashSet();
  }
}
