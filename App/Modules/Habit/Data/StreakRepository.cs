using App.StartUp.Database;
using CSharp_Result;
using Domain.Habit;
using Domain.Penalty;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Habit.Data;

public class StreakRepository(MainDbContext db, ILogger<StreakRepository> logger) : IStreakRepository
{
  public async Task<Result<HashSet<DateOnly>>> GetCompletedInRange(Guid habitId, DateOnly start, DateOnly end)
  {
    try
    {
      var results = await (from he in db.HabitExecutions
                           join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                           where hv.HabitId == habitId
                                 && he.Date >= start
                                 && he.Date <= end
                                 && he.Status == App.Modules.HabitExecution.Data.HabitExecutionStatusData.Completed
                           select he.Date)
        .ToListAsync();
      return results.ToHashSet();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetCompletedInRange failed for HabitId={HabitId}", habitId);
      throw;
    }
  }

  public async Task<Result<Dictionary<Guid, List<Domain.Habit.HabitExecutionRecord>>>> GetExecutionsForHabits(
    IReadOnlyCollection<Guid> habitIds)
  {
    try
    {
      var items = await (from he in db.HabitExecutions
                         join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                         where habitIds.Contains(hv.HabitId)
                         orderby he.Date
                         select new { hv.HabitId, he.Date, he.Status, he.CompletedAt })
        .AsNoTracking()
        .ToListAsync();

      return items
        .GroupBy(it => it.HabitId)
        .ToDictionary(g => g.Key, g => g.Select(it => new Domain.Habit.HabitExecutionRecord
        {
          Date = it.Date,
          Status = it.Status switch
          {
            App.Modules.HabitExecution.Data.HabitExecutionStatusData.Completed => Domain.Habit.ExecutionStatus.Completed,
            App.Modules.HabitExecution.Data.HabitExecutionStatusData.Failed => Domain.Habit.ExecutionStatus.Failed,
            App.Modules.HabitExecution.Data.HabitExecutionStatusData.Skipped => Domain.Habit.ExecutionStatus.Skipped,
            App.Modules.HabitExecution.Data.HabitExecutionStatusData.Frozen => Domain.Habit.ExecutionStatus.Freeze,
            App.Modules.HabitExecution.Data.HabitExecutionStatusData.Vacation => Domain.Habit.ExecutionStatus.Vacation,
            _ => Domain.Habit.ExecutionStatus.Failed
          },
          CompletedAt = it.CompletedAt,
          Notes = null
        }).ToList());
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetExecutionsForHabits failed for {Count} habits", habitIds.Count);
      throw;
    }
  }

  public async Task<Result<Dictionary<Guid, DateOnly>>> GetStreakResets(IReadOnlyCollection<Guid> habitIds)
  {
    try
    {
      var rows = await db.Habits.AsNoTracking()
        .Where(h => habitIds.Contains(h.Id) && h.StreakResetOn != null)
        .Select(h => new { h.Id, h.StreakResetOn })
        .ToListAsync();
      return rows.ToDictionary(r => r.Id, r => r.StreakResetOn!.Value);
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetStreakResets failed for {Count} habits", habitIds.Count);
      throw;
    }
  }

  public async Task<Result<List<Domain.Habit.HabitDebtItem>>> GetOpenDebtsForHabit(Guid habitId)
  {
    try
    {
      var rows = await (from he in db.HabitExecutions
                        join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                        where hv.HabitId == habitId
                              && he.Status == App.Modules.HabitExecution.Data.HabitExecutionStatusData.Failed
                              // Owed until its penalty is Charged (paid). HabitExecutions.PaymentProcessed is
                              // never set to true anywhere, so it cannot tell paid from unpaid. A Held penalty
                              // (its charity was decommissioned) is not owed: the user did not cause the hold.
                              && !db.Penalties.Any(p => p.HabitExecutionId == he.Id
                                                        && (p.Status == (int)PenaltyStatus.Charged
                                                            || p.Status == (int)PenaltyStatus.Held))
                        select new
                        {
                          he.Id,
                          he.Date,
                          hv.HabitId,
                          HabitVersionId = hv.Id,
                          hv.StakeCents,
                          hv.RatioBasisPoints,
                          hv.StakeCurrency,
                          hv.CharityId,
                          hv.Task
                        })
        .AsNoTracking()
        .ToListAsync();

      var items = rows.Select(r =>
      {
        var amountCents = (long)r.StakeCents * r.RatioBasisPoints / 10_000L;
        var amount = amountCents / 100m;
        return new Domain.Habit.HabitDebtItem(
          r.Id,
          r.HabitId,
          r.HabitVersionId,
          r.Date,
          amount,
          r.StakeCurrency,
          r.CharityId,
          r.Task
        );
      }).ToList();

      return items;
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetOpenDebtsForHabit failed for HabitId={HabitId}", habitId);
      throw;
    }
  }

  public async Task<Result<List<Domain.Habit.HabitDebtItem>>> GetOpenDebtsForUser(string userId)
  {
    try
    {
      var rows = await (from he in db.HabitExecutions
                        join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                        join h in db.Habits on hv.HabitId equals h.Id
                        where h.UserId == userId
                              && he.Status == App.Modules.HabitExecution.Data.HabitExecutionStatusData.Failed
                              // Owed until its penalty is Charged (paid). HabitExecutions.PaymentProcessed is
                              // never set to true anywhere, so it cannot tell paid from unpaid. A Held penalty
                              // (its charity was decommissioned) is not owed: the user did not cause the hold.
                              && !db.Penalties.Any(p => p.HabitExecutionId == he.Id
                                                        && (p.Status == (int)PenaltyStatus.Charged
                                                            || p.Status == (int)PenaltyStatus.Held))
                        select new
                        {
                          he.Id,
                          he.Date,
                          hv.HabitId,
                          HabitVersionId = hv.Id,
                          hv.StakeCents,
                          hv.RatioBasisPoints,
                          hv.StakeCurrency,
                          hv.CharityId,
                          hv.Task
                        })
        .AsNoTracking()
        .ToListAsync();

      var items = rows.Select(r =>
      {
        var amountCents = (long)r.StakeCents * r.RatioBasisPoints / 10_000L;
        var amount = amountCents / 100m;
        return new Domain.Habit.HabitDebtItem(
          r.Id,
          r.HabitId,
          r.HabitVersionId,
          r.Date,
          amount,
          r.StakeCurrency,
          r.CharityId,
          r.Task
        );
      }).ToList();

      return items;
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetOpenDebtsForUser failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<int>> GetUserMaxStreakAcrossHabits(string userId)
  {
    try
    {
      // For each habit of user, compute max streak and take the max
      var habitIds = await (from h in db.Habits
                            where h.UserId == userId && h.DeletedAt == null
                            select h.Id)
        .ToListAsync();
      if (habitIds.Count == 0) return 0;

      // Preload executions ordered by habit/date
      var events = await (from he in db.HabitExecutions
                          join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                          join h in db.Habits on hv.HabitId equals h.Id
                          where h.UserId == userId && h.DeletedAt == null
                          orderby hv.HabitId, he.Date
                          select new { hv.HabitId, he.Date, he.Status })
        .AsNoTracking()
        .ToListAsync();

      int globalMax = 0;
      Guid currentHabit = Guid.Empty;
      int cur = 0, max = 0;
      foreach (var e in events)
      {
        if (e.HabitId != currentHabit)
        {
          if (max > globalMax) globalMax = max;
          currentHabit = e.HabitId;
          cur = 0; max = 0;
        }
        if (e.Status == App.Modules.HabitExecution.Data.HabitExecutionStatusData.Completed)
        {
          cur++; if (cur > max) max = cur;
        }
        else if (e.Status == App.Modules.HabitExecution.Data.HabitExecutionStatusData.Failed)
        {
          cur = 0;
        }
      }
      if (max > globalMax) globalMax = max;
      return globalMax;
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetUserMaxStreakAcrossHabits failed for UserId={UserId}", userId);
      throw;
    }
  }
}
