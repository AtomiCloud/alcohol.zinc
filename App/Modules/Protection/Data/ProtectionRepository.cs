using App.Modules.Check.Data;
using App.Modules.Notification.Data;
using App.Modules.Subscription.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Exceptions;
using Domain.Notification;
using Domain.Protection;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Protection.Data;

public class ProtectionRepository(MainDbContext db, ILogger<ProtectionRepository> logger) : IProtectionRepository
{
  public async Task<Result<UserProtectionPrincipal?>> GetProtection(string userId)
  {
    try
    {
      var data = await db.UserProtections.AsNoTracking().Where(x => x.UserId == userId).FirstOrDefaultAsync();
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetProtection failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<bool>> IsPolicyActive(string policy)
  {
    try
    {
      return await db.PolicyActivations.AsNoTracking().AnyAsync(x => x.Key == policy);
    }
    catch (Exception e)
    {
      logger.LogError(e, "IsPolicyActive failed for Policy={Policy}", policy);
      throw;
    }
  }

  public Task<Result<FreezeBalance>> Reconcile(string userId, Func<ProtectionSnapshot, ProtectionChange> reconcile)
    => this.Locked(userId, "Reconcile", async (row, snapshot) =>
    {
      var change = await this.Apply(row, snapshot, reconcile);
      return (Result<FreezeBalance>)new FreezeBalance(row.FreezeCurrent, change.Cap, Policy(snapshot));
    });

  public Task<Result<bool>> TryConsumeFreeze(string userId, DateOnly date,
    Func<ProtectionSnapshot, ProtectionChange> reconcile)
    => this.Locked(userId, "TryConsumeFreeze", async (row, snapshot) =>
    {
      // Reconcile even at zero: an unclaimed starter allowance is granted before the spend.
      await this.Apply(row, snapshot, reconcile);
      // A date already protected stays protected without a second debit, even after a downgrade.
      if (await db.FreezeConsumptions.AnyAsync(x => x.UserId == userId && x.Date == date))
        return (Result<bool>)true;
      if (row.FreezeCurrent <= 0) return (Result<bool>)false;

      row.FreezeCurrent -= 1;
      row.UpdatedAt = snapshot.NowUtc;
      db.FreezeConsumptions.Add(new FreezeConsumptionData { UserId = userId, Date = date });
      await db.SaveChangesAsync();
      return (Result<bool>)true;
    });

  public Task<Result<WeekStepResult>> EvaluateWeek(string userId,
    Func<ProtectionSnapshot, ProtectionChange> reconcile,
    Func<ProtectionSnapshot, ProtectionChange, DateOnly?> planWeek,
    Func<ProtectionSnapshot, ProtectionChange, WeekCounts, WeekDecision?> decide)
    => this.Locked(userId, "EvaluateWeek", async (row, snapshot) =>
    {
      var change = await this.Apply(row, snapshot, reconcile);
      if (planWeek(snapshot, change) is not { } week) return (Result<WeekStepResult>)new WeekStepResult(WeekStep.NoWeekDue);

      var counts = await this.CountWeek(userId, week);
      if (decide(snapshot, change, counts) is not { } decision)
        return (Result<WeekStepResult>)new WeekStepResult(WeekStep.Deferred, week);

      // The unique (UserId, WeekStart) row and the user's lock make the credit happen once.
      db.UserFreezeWeekAwards.Add(new UserFreezeWeekAwardData
      {
        UserId = userId,
        WeekStart = week,
        Timezone = snapshot.Timezone ?? string.Empty,
        EvaluatedAtUtc = snapshot.NowUtc,
        Amount = decision.Amount,
        Outcome = (byte)decision.Outcome
      });
      row.FreezeCurrent += decision.Amount;
      row.LastEvaluatedWeek = week;
      row.UpdatedAt = snapshot.NowUtc;
      await db.SaveChangesAsync();
      return (Result<WeekStepResult>)new WeekStepResult(WeekStep.Recorded, week, decision.Outcome, decision.Amount);
    });

  public async Task<Result<List<DayStatusCount>>> CountDays(string userId, DateOnly from, DateOnly to)
  {
    try
    {
      var rows = await db.HabitChecks.AsNoTracking()
        .Where(c => c.Habit!.UserId == userId && c.LocalDate >= from && c.LocalDate <= to)
        .GroupBy(c => new { c.LocalDate, c.Status })
        .Select(g => new { g.Key.LocalDate, g.Key.Status, Count = g.Count() })
        .ToListAsync();
      return rows.Select(r => new DayStatusCount(r.LocalDate, r.Status.ToDomain(), r.Count)).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "CountDays failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<List<string>>> ListUserIds(string? afterUserId, int limit)
  {
    try
    {
      var q = db.Users.AsNoTracking().AsQueryable();
      if (afterUserId != null) q = q.Where(x => string.Compare(x.Id, afterUserId) > 0);
      return await q.OrderBy(x => x.Id).Select(x => x.Id).Take(limit).ToListAsync();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListUserIds failed after {UserId}", afterUserId);
      throw;
    }
  }

  private static string? Policy(ProtectionSnapshot s) => s.PolicyActive ? FreezePolicies.StarterWeeklyV1 : null;

  // Writes the decided state and posts its one-time notice in the same transaction.
  private async Task<ProtectionChange> Apply(UserProtectionData row, ProtectionSnapshot snapshot,
    Func<ProtectionSnapshot, ProtectionChange> reconcile)
  {
    var change = reconcile(snapshot with { Protection = row.ToRecord() });
    if (change.Protection != row.ToRecord())
    {
      row.ToData(change.Protection);
      row.UpdatedAt = snapshot.NowUtc;
    }

    if (change.Notice is { } n &&
        !await db.InboxNotifications.AnyAsync(x => x.UserId == row.UserId && x.DedupeKey == n.DedupeKey))
      db.InboxNotifications.Add(new InboxNotificationData
      {
        UserId = row.UserId,
        Kind = InboxKinds.FreezePolicy,
        Title = n.Title,
        Body = n.Body,
        Data = n.Data,
        DedupeKey = n.DedupeKey
      });

    await db.SaveChangesAsync();
    return change;
  }

  // Aggregates the user's recorded checks of one week, deleted and disabled habits included.
  private async Task<WeekCounts> CountWeek(string userId, DateOnly week)
  {
    var end = week.AddDays(7);
    var rows = await db.HabitChecks.AsNoTracking()
      .Where(c => c.Habit!.UserId == userId && c.LocalDate >= week && c.LocalDate < end)
      .GroupBy(c => c.Status)
      .Select(g => new { Status = g.Key, Count = g.Count(), Last = g.Max(c => c.DeadlineUtc) })
      .ToListAsync();
    int N(HabitCheckStatusData s) => rows.Where(r => r.Status == s).Sum(r => r.Count);
    DateTime? last = rows.Count == 0 ? null : rows.Max(r => r.Last);
    return new WeekCounts(N(HabitCheckStatusData.Done), N(HabitCheckStatusData.Vacation),
      N(HabitCheckStatusData.Missed), N(HabitCheckStatusData.Skipped), N(HabitCheckStatusData.Frozen),
      N(HabitCheckStatusData.Pending), last);
  }

  // One transaction under the user's lock (taken before any row is read): loads the protection row
  // (creating it), the subscription, timezone and policy marker, then runs the operation.
  private async Task<Result<T>> Locked<T>(string userId, string op,
    Func<UserProtectionData, ProtectionSnapshot, Task<Result<T>>> run)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      await db.Database.LockUser(userId);
      var now = DateTime.UtcNow;
      // A row tracked from an earlier call in this scope (a worker tick, a settle batch) would come
      // back stale from a query, so re-read it now that the lock is held.
      var row = db.UserProtections.Local.FirstOrDefault(x => x.UserId == userId);
      if (row != null) await db.Entry(row).ReloadAsync();
      else row = await db.UserProtections.Where(x => x.UserId == userId).FirstOrDefaultAsync();
      if (row == null)
      {
        row = new UserProtectionData { UserId = userId, FreezeCurrent = 0, UpdatedAt = now };
        db.UserProtections.Add(row);
        await db.SaveChangesAsync();
      }

      var sub = await db.UserSubscriptions.AsNoTracking().Where(x => x.UserId == userId).FirstOrDefaultAsync();
      var tz = await db.Configurations.AsNoTracking().Where(x => x.UserId == userId)
        .Select(x => x.Timezone).FirstOrDefaultAsync();
      var active = await db.PolicyActivations.AsNoTracking().AnyAsync(x => x.Key == FreezePolicies.StarterWeeklyV1);
      var snapshot = new ProtectionSnapshot(userId, row.ToRecord(), sub?.ToPrincipal(), tz, active, now);

      var result = await run(row, snapshot);
      if (result.IsFailure())
      {
        await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        return result;
      }

      await tx.CommitAsync();
      return result;
    }
    catch (Exception e) when (UserLock.IsLockTimeout(e))
    {
      logger.LogWarning("{Op} for UserId={UserId} timed out waiting for the user's lock", op, userId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      return new UserBusyException(userId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "{Op} failed for UserId={UserId}", op, userId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }
}
