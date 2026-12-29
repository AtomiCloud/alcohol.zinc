using CSharp_Result;
using Domain.Check;
using Domain.Entitlement;
using Domain.Exceptions;
using Domain.NfcTag;
using Domain.Proof;
using Microsoft.Extensions.Logging;

namespace Domain.Habit;

public class HabitService(
  IHabitRepository repo,
  IEntitlementService entitlementService,
  ICheckService checkService,
  IProofRouter proofRouter,
  INfcTagRepository nfcTags,
  ILogger<HabitService> logger
) : IHabitService
{
  public Task<Result<List<HabitVersionPrincipal>>> SearchHabits(HabitSearch habitSearch)
  {
    return repo.SearchHabits(habitSearch);
  }

  public Task<Result<HabitVersionPrincipal?>> GetCurrentHabitVersion(string userId, Guid habitId)
    => repo.GetCurrentVersion(userId, habitId);

  public Task<Result<List<HabitPrincipal>>> GetHabits(string userId, List<Guid> habitIds)
    => repo.GetHabits(habitIds).Then(habits => habits.Where(h => h.UserId == userId).ToList(), Errors.MapNone);

  public Task<Result<HabitVersionPrincipal>> Create(string userId, HabitVersionRecord versionRecord, Guid? routineId,
    string? pictureKey = null)
  {
    return entitlementService.HabitQuota(userId)
      .ThenAwait(quota => repo.Create(userId, versionRecord, routineId, quota, pictureKey));
  }

  public async Task<Result<HabitVersionPrincipal?>> Update(string userId, Guid habitId,
    HabitVersionRecord versionRecord, bool enabled, string? pictureKey = null)
  {
    // First verify the habit belongs to the user
    var habitResult = await repo.GetHabit(habitId);
    HabitPrincipal? habit = habitResult;

    if (habit == null || habit.UserId != userId)
    {
      return (HabitVersionPrincipal?)null;
    }

    // A quest habit keeps the shared task, days and locked timezone, has no money stake, and stays
    // on until the quest ends: leaving the quest is the way out. Reminder and time stay editable.
    if (habit.Record.ChallengeId != null)
    {
      var current = (HabitVersionPrincipal?)await repo.GetCurrentVersion(userId, habitId);
      if (current == null) return (HabitVersionPrincipal?)null;
      if (!enabled || ChangesSharedParts(current.Record, versionRecord) || versionRecord.Stake.Amount != 0)
        return new Challenge.ChallengeException(Challenge.ChallengeError.HabitLocked);
    }

    if (enabled && !habit.Record.Enabled)
    {
      var allowed = await entitlementService.EnsureHabitsAllowed(userId);
      if (allowed.IsFailure()) return allowed.FailureOrDefault();
    }

    var updated = await repo.Update(habitId, userId, versionRecord, enabled, pictureKey);
    if (updated.IsSuccess() && updated.Get() != null)
    {
      // Days, deadline or enabled may have changed: move this habit's pending checks.
      var retimed = await checkService.RetimePending(userId, [habitId]);
      if (retimed.IsFailure()) logger.LogError(retimed.FailureOrDefault(), "Retiming checks failed for HabitId={HabitId}", habitId);
    }
    return updated;
  }

  public async Task<Result<Unit?>> Delete(Guid habitId, string userId)
  {
    var habit = (HabitPrincipal?)await repo.GetHabit(habitId);
    if (habit is { Record.ChallengeId: not null } && habit.UserId == userId)
      return new Challenge.ChallengeException(Challenge.ChallengeError.HabitLocked);
    return await repo.Delete(habitId, userId);
  }

  // The parts every member of a challenge shares: the task, the days and the locked timezone.
  public static bool ChangesSharedParts(HabitVersionRecord current, HabitVersionRecord next) =>
    current.Task != next.Task || current.Timezone != next.Timezone
    || !current.DaysOfWeek.Select(d => d.ToLowerInvariant()).ToHashSet()
      .SetEquals(next.DaysOfWeek.Select(d => d.ToLowerInvariant()));

  public Task<Result<List<Guid>>> Reorder(string userId, List<Guid> habitIds)
  {
    return repo.GetOrderedIds(userId)
      .Then(current => HabitOrder.Merge(current, habitIds))
      .ThenAwait(order => repo.SetOrder(userId, order).Then(_ => order, Errors.MapNone));
  }

  public async Task<Result<CompletedHabit>> CompleteHabit(string userId, Guid habitVersionId, string? notes)
  {
    var hv = (HabitVersionPrincipal?)await repo.GetVersion(habitVersionId);
    if (hv == null) return NotCompletable(habitVersionId);

    // The app, widget and NFC tap complete through the manual proof plugin.
    var now = DateTime.UtcNow;
    var routed = await proofRouter.Route(new ProofEvent
    {
      PluginKey = ManualProofPlugin.Key,
      UserId = userId,
      HabitId = hv.HabitId,
      ExternalId = Guid.NewGuid().ToString(),
      OccurredAtUtc = now,
      Notes = notes
    });
    if (routed.IsFailure()) return routed.FailureOrDefault();
    if (routed.Get().SingleOrDefault()?.Execution is { } execution)
      return new CompletedHabit(execution, ManualProofPlugin.Key);

    // Nothing was open: a day another proof (or an earlier tap) already completed is a success.
    var done = await checkService.DoneAt(userId, hv.HabitId, now);
    if (done.IsFailure()) return done.FailureOrDefault();
    return done.Get() is { } d
      ? new CompletedHabit(d.Execution, d.Check.Record.SettledBy ?? ManualProofPlugin.Key)
      : NotCompletable(habitVersionId);
  }

  public async Task<Result<HabitExecutionPrincipal>> SkipHabit(string userId, Guid habitVersionId, string? notes,
    Allowance.UserMonthWindow month)
  {
    var hv = (HabitVersionPrincipal?)await repo.GetVersion(habitVersionId);
    if (hv == null) return NotCompletable(habitVersionId);

    var quota = await entitlementService.SkipQuota(userId);
    if (quota.IsFailure()) return quota.FailureOrDefault();
    var skipped = await checkService.Skip(userId, hv.HabitId, notes,
      new SkipQuota(quota.Get(), month.MonthStart, month.MonthEnd));
    if (skipped.IsFailure()) return skipped.FailureOrDefault();
    var execution = skipped.Get();
    if (execution == null) return NotCompletable(habitVersionId);
    return execution;
  }

  public async Task<Result<CheckPrincipal>> UndoCompletion(string userId, Guid habitVersionId, DateOnly? localDate,
    DateTime? nowUtc = null)
  {
    var hv = (HabitVersionPrincipal?)await repo.GetVersion(habitVersionId);
    if (hv == null)
      return new NotFoundException("Habit not found", typeof(HabitVersionPrincipal), habitVersionId.ToString());
    var tagged = await nfcTags.ListTaggedHabits(userId);
    if (tagged.IsFailure()) return tagged.FailureOrDefault();
    return await checkService.Undo(userId, hv.HabitId, localDate, tagged.Get().Contains(hv.HabitId), nowUtc);
  }

  // Same failure the endpoints returned before checks existed (404).
  private static NotFoundException NotCompletable(Guid habitVersionId) =>
    new("Habit not found, not enabled, not scheduled for this day, or already has execution",
      typeof(HabitExecutionPrincipal), habitVersionId.ToString());

  public Task<Result<List<HabitExecutionPrincipal>>> SearchHabitExecutions(string userId,
    HabitExecutionSearch habitExecutionSearch)
  {
    return repo.SearchHabitExecutions(userId, habitExecutionSearch);
  }
}
