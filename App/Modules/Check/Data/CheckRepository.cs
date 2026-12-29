using App.Error.V1;
using App.Modules.Habit.Data;
using App.Modules.HabitExecution.Data;
using App.StartUp.Database;
using App.Utility;
using CSharp_Result;
using Domain.Check;
using Domain.Exceptions;
using Domain.Habit;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace App.Modules.Check.Data;

public class CheckRepository(MainDbContext db, ILogger<CheckRepository> logger) : ICheckRepository
{
  // A claimed outbox event whose worker crashed becomes claimable again after this.
  private static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(10);

  public async Task<Result<List<SchedulableHabit>>> ListSchedulableHabits(string? userId, List<Guid>? habitIds)
  {
    try
    {
      var query = from h in db.Habits
                  join hv in db.HabitVersions on new { h.Id, h.Version } equals new { Id = hv.HabitId, hv.Version }
                  join c in db.Configurations on h.UserId equals c.UserId into cs
                  from c in cs.DefaultIfEmpty()
                  join b in db.ProofBindings on h.Id equals b.HabitId into bs
                  from b in bs.DefaultIfEmpty()
                  where h.Enabled && !h.Paused && h.DeletedAt == null
                  select new
                  {
                    h.Id,
                    h.UserId,
                    VersionId = hv.Id,
                    hv.DaysOfWeek,
                    HabitTimezone = hv.Timezone,
                    UserTimezone = c == null ? null : c.Timezone,
                    ProofKey = b == null ? null : b.PluginKey,
                    hv.HabitTime,
                    hv.NotificationTime,
                    h.SortOrder,
                    h.ChallengeId,
                    h.StartsOn,
                    h.EndsOn
                  };
      if (userId != null) query = query.Where(x => x.UserId == userId);
      if (habitIds != null) query = query.Where(x => habitIds.Contains(x.Id));

      var rows = await query.AsNoTracking().ToListAsync();
      // The user's timezone (Configuration) wins; fall back to the habit's when it's unknown. A
      // challenge habit keeps its own timezone, locked for the challenge, even when the user travels.
      return rows.Select(x => new SchedulableHabit(
          x.Id, x.UserId, x.VersionId, x.DaysOfWeek,
          x.ChallengeId == null && x.UserTimezone != null && TimeZoneInfo.TryFindSystemTimeZoneById(x.UserTimezone, out _)
            ? x.UserTimezone
            : x.HabitTimezone,
          x.ProofKey,
          x.HabitTime ?? x.NotificationTime,
          x.SortOrder,
          x.StartsOn,
          x.EndsOn))
        .ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListSchedulableHabits failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<int>> CreatePending(List<NewCheck> checks)
  {
    try
    {
      if (checks.Count == 0) return 0;
      var habitIds = checks.Select(c => c.HabitId).ToArray();
      var dates = checks.Select(c => c.LocalDate).ToArray();
      var tzs = checks.Select(c => c.Timezone).ToArray();
      var opens = checks.Select(c => DateTime.SpecifyKind(c.OpensAtUtc, DateTimeKind.Utc)).ToArray();
      var deadlines = checks.Select(c => DateTime.SpecifyKind(c.DeadlineUtc, DateTimeKind.Utc)).ToArray();
      return await db.Database.ExecuteSqlAsync($@"
        INSERT INTO ""HabitChecks"" (""Id"", ""HabitId"", ""LocalDate"", ""Timezone"", ""OpensAtUtc"", ""DeadlineUtc"", ""Status"")
        SELECT gen_random_uuid(), x.h, x.d, x.tz, x.o, x.dl, {(int)HabitCheckStatusData.Pending}
        FROM unnest({habitIds}::uuid[], {dates}::date[], {tzs}::text[], {opens}::timestamptz[], {deadlines}::timestamptz[])
          AS x(h, d, tz, o, dl)
        ON CONFLICT (""HabitId"", ""LocalDate"") DO NOTHING");
    }
    catch (Exception e)
    {
      logger.LogError(e, "CreatePending failed for {Count} checks", checks.Count);
      throw;
    }
  }

  public async Task<Result<List<CheckPrincipal>>> ListDuePending(DateTime deadlineBeforeUtc,
    IReadOnlyDictionary<string, DateTime> slowProofs, int limit)
  {
    try
    {
      var cutoff = DateTime.SpecifyKind(deadlineBeforeUtc, DateTimeKind.Utc);
      var slowKeys = slowProofs.Keys.ToList();
      var due = db.HabitChecks
        .Where(c => c.Status == HabitCheckStatusData.Pending && c.DeadlineUtc <= cutoff &&
                    !db.ProofBindings.Any(b => b.HabitId == c.HabitId && slowKeys.Contains(b.PluginKey)));
      foreach (var (key, before) in slowProofs)
      {
        var slowCutoff = DateTime.SpecifyKind(before, DateTimeKind.Utc);
        due = due.Concat(db.HabitChecks
          .Where(c => c.Status == HabitCheckStatusData.Pending && c.DeadlineUtc <= slowCutoff &&
                      db.ProofBindings.Any(b => b.HabitId == c.HabitId && b.PluginKey == key)));
      }

      var data = await due.AsNoTracking()
        .OrderBy(c => c.DeadlineUtc)
        .Take(limit)
        .ToListAsync();
      return data.Select(x => x.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListDuePending failed");
      throw;
    }
  }

  public async Task<Result<List<CheckPrincipal>>> ListPending(List<Guid> habitIds)
  {
    try
    {
      var data = await db.HabitChecks.AsNoTracking()
        .Where(c => c.Status == HabitCheckStatusData.Pending && habitIds.Contains(c.HabitId))
        .ToListAsync();
      return data.Select(x => x.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListPending failed");
      throw;
    }
  }

  public async Task<Result<List<CheckPrincipal>>> ListForDate(List<Guid> habitIds, DateOnly localDate)
  {
    try
    {
      var data = await db.HabitChecks.AsNoTracking()
        .Where(c => c.LocalDate == localDate && habitIds.Contains(c.HabitId))
        .ToListAsync();
      return data.Select(x => x.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListForDate failed for Date={Date}", localDate);
      throw;
    }
  }

  public async Task<Result<List<CheckPrincipal>>> ListCovering(Guid habitId, DateTime atUtc)
  {
    try
    {
      var at = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
      var data = await db.HabitChecks.AsNoTracking()
        .Where(c => c.HabitId == habitId && c.OpensAtUtc <= at && c.DeadlineUtc > at)
        .ToListAsync();
      return data.Select(x => x.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListCovering failed for HabitId={HabitId}", habitId);
      throw;
    }
  }

  public async Task<Result<CheckPrincipal?>> Get(Guid id)
  {
    try
    {
      var data = await db.HabitChecks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get check failed for CheckId={CheckId}", id);
      throw;
    }
  }

  public async Task<Result<HabitExecutionPrincipal?>> GetExecution(Guid executionId)
  {
    try
    {
      var data = await db.HabitExecutions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == executionId);
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetExecution failed for ExecutionId={ExecutionId}", executionId);
      throw;
    }
  }

  public async Task<Result<CheckPrincipal?>> Get(Guid habitId, DateOnly localDate)
  {
    try
    {
      var data = await db.HabitChecks.AsNoTracking()
        .FirstOrDefaultAsync(c => c.HabitId == habitId && c.LocalDate == localDate);
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get check failed for HabitId={HabitId} Date={Date}", habitId, localDate);
      throw;
    }
  }

  public async Task<Result<bool>> UpdatePendingWindow(Guid id, string timezone, DateTime opensAtUtc, DateTime deadlineUtc)
  {
    try
    {
      var opens = DateTime.SpecifyKind(opensAtUtc, DateTimeKind.Utc);
      var deadline = DateTime.SpecifyKind(deadlineUtc, DateTimeKind.Utc);
      var n = await db.HabitChecks
        .Where(c => c.Id == id && c.Status == HabitCheckStatusData.Pending)
        .ExecuteUpdateAsync(s => s
          .SetProperty(c => c.Timezone, timezone)
          .SetProperty(c => c.OpensAtUtc, opens)
          .SetProperty(c => c.DeadlineUtc, deadline));
      return n > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "UpdatePendingWindow failed for CheckId={CheckId}", id);
      throw;
    }
  }

  public async Task<Result<int>> DeletePending(List<Guid> ids)
  {
    try
    {
      return await db.HabitChecks
        .Where(c => ids.Contains(c.Id) && c.Status == HabitCheckStatusData.Pending)
        .ExecuteDeleteAsync();
    }
    catch (Exception e)
    {
      logger.LogError(e, "DeletePending failed");
      throw;
    }
  }

  public async Task<Result<HashSet<Guid>>> ListRecorded(List<Guid> checkIds)
  {
    try
    {
      var ids = await (from c in db.HabitChecks
                       where checkIds.Contains(c.Id)
                             && (from he in db.HabitExecutions
                                 join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                                 where hv.HabitId == c.HabitId && he.Date == c.LocalDate
                                 select he.Id).Any()
                       select c.Id).ToListAsync();
      return ids.ToHashSet();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListRecorded failed");
      throw;
    }
  }

  public async Task<Result<bool>> EvidenceExists(Guid habitId, string proofKey, string externalId)
  {
    try
    {
      return await db.HabitEvidence.AsNoTracking()
        .AnyAsync(x => x.HabitId == habitId && x.ProofKey == proofKey && x.ExternalId == externalId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "EvidenceExists failed for HabitId={HabitId}", habitId);
      throw;
    }
  }

  public async Task<Result<SettleOutcome?>> Settle(SettleCheck cmd)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      // The user's lock first, before the check's row lock, like every other holder of both.
      await db.Database.LockUser(cmd.UserId);

      // Lock the check so concurrent settles serialize; only a Pending check settles.
      var check = (await db.HabitChecks
          .FromSqlRaw(@"SELECT * FROM ""HabitChecks"" WHERE ""Id"" = {0} FOR UPDATE", cmd.CheckId)
          .ToListAsync())
        .FirstOrDefault();
      if (check == null || check.Status != HabitCheckStatusData.Pending)
        return await Abort();

      if (cmd.Evidence != null && await db.HabitEvidence.AnyAsync(x =>
            x.HabitId == check.HabitId && x.ProofKey == cmd.Evidence.ProofKey &&
            x.ExternalId == cmd.Evidence.ExternalId))
        return await Abort();

      // A user's skip counts against the month's skips, under the user's lock.
      if (cmd is { Status: CheckStatus.Skipped, SkipQuota: { } skips } &&
          await HabitRepository.CountSkips(db, cmd.UserId, skips.MonthStart, skips.MonthEnd) >= skips.Quota.Limit)
      {
        await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        return new TierInsufficient(skips.Quota.Tier, skips.Quota.Key, skips.Quota.Limit).ToException();
      }

      // A day another writer already recorded (an older release, or a legacy execution)
      // stays as it is: the check adopts that execution instead of adding a second one.
      var executionId = Guid.NewGuid();
      var settledAt = DateTime.SpecifyKind(cmd.SettledAtUtc, DateTimeKind.Utc);
      DateTime? completedAt = cmd.CompletedAtUtc == null
        ? null
        : DateTime.SpecifyKind(cmd.CompletedAtUtc.Value, DateTimeKind.Utc);
      var inserted = await db.Database.ExecuteSqlAsync($@"
        INSERT INTO ""HabitExecutions"" (""Id"", ""HabitVersionId"", ""Date"", ""Status"", ""CompletedAt"", ""Notes"", ""PaymentProcessed"")
        SELECT {executionId}, {cmd.HabitVersionId}, {check.LocalDate}, {(int)cmd.Status.ToExecutionStatus()}, {completedAt}, {cmd.Notes}, false
        WHERE NOT EXISTS (
          SELECT 1 FROM ""HabitExecutions"" he
          JOIN ""HabitVersions"" settled ON settled.""Id"" = he.""HabitVersionId""
          WHERE settled.""HabitId"" = {check.HabitId} AND he.""Date"" = {check.LocalDate}
        )");
      var adopted = inserted == 0;

      var execution = adopted
        ? await (from he in db.HabitExecutions
                 join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                 where hv.HabitId == check.HabitId && he.Date == check.LocalDate
                 orderby he.Id
                 select he).AsNoTracking().FirstAsync()
        : await db.HabitExecutions.AsNoTracking().FirstAsync(x => x.Id == executionId);
      var status = adopted ? execution.Status.ToCheckStatus().ToData() : cmd.Status.ToData();

      check.Status = status;
      check.SettledAtUtc = settledAt;
      check.SettledBy = adopted ? "adopted" : cmd.SettledBy;
      check.ExecutionId = execution.Id;

      if (cmd.Evidence != null && !adopted)
      {
        db.HabitEvidence.Add(new HabitEvidenceData
        {
          HabitId = check.HabitId,
          CheckId = check.Id,
          ProofKey = cmd.Evidence.ProofKey,
          ExternalId = cmd.Evidence.ExternalId,
          Passed = cmd.Evidence.Verdict == EvidenceVerdict.Passed,
          OccurredAtUtc = DateTime.SpecifyKind(cmd.Evidence.OccurredAtUtc, DateTimeKind.Utc),
          ReceivedAtUtc = settledAt,
          Data = cmd.Evidence.Data
        });
      }

      db.CheckEvents.Add(new CheckEventData
      {
        CheckId = check.Id,
        HabitId = check.HabitId,
        UserId = cmd.UserId,
        Type = "CheckSettled",
        Outcome = status,
        ExecutionId = execution.Id,
        CreatedAtUtc = settledAt,
        NextAttemptAtUtc = settledAt,
        Tier = cmd.Tier
      });

      await db.SaveChangesAsync();
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return new SettleOutcome(execution.ToPrincipal(), adopted);
    }
    catch (Exception e) when (e is UniqueConstraintException or PostgresException { SqlState: "23505" })
    {
      // Lost a race to another writer for the same evidence or day: nothing changed.
      return await Abort();
    }
    catch (Exception e) when (UserLock.IsLockTimeout(e))
    {
      logger.LogWarning("Settle of CheckId={CheckId} timed out waiting for UserId={UserId}'s lock", cmd.CheckId,
        cmd.UserId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      return new UserBusyException(cmd.UserId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Settle failed for CheckId={CheckId}", cmd.CheckId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }

    async Task<Result<SettleOutcome?>> Abort()
    {
      await tx.RollbackAsync();
      // Drop tracked changes so a later SaveChanges on this scoped context doesn't replay them.
      db.ChangeTracker.Clear();
      return (SettleOutcome?)null;
    }
  }

  public async Task<Result<bool>> Reopen(Guid checkId, string userId, string proofKey, string externalId)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      // Same lock order as Settle: the user's lock, then the check's row.
      await db.Database.LockUser(userId);
      var check = (await db.HabitChecks
          .FromSqlRaw(@"SELECT * FROM ""HabitChecks"" WHERE ""Id"" = {0} FOR UPDATE", checkId)
          .ToListAsync())
        .FirstOrDefault();
      var evidence = check == null
        ? null
        : await db.HabitEvidence.FirstOrDefaultAsync(x =>
          x.CheckId == check.Id && x.ProofKey == proofKey && x.ExternalId == externalId);
      if (check is not { Status: HabitCheckStatusData.Done } || check.SettledBy != proofKey || evidence == null)
      {
        await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        return false;
      }

      // The settle's events go too. A Done fires no stake today; a later Done or Missed writes its own.
      var executionId = check.ExecutionId;
      await db.CheckEvents.Where(x => x.CheckId == check.Id).ExecuteDeleteAsync();
      db.HabitEvidence.Remove(evidence);
      check.Status = HabitCheckStatusData.Pending;
      check.SettledAtUtc = null;
      check.SettledBy = null;
      check.ExecutionId = null;
      await db.SaveChangesAsync();
      if (executionId is { } id) await db.HabitExecutions.Where(x => x.Id == id).ExecuteDeleteAsync();

      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return true;
    }
    catch (Exception e) when (UserLock.IsLockTimeout(e))
    {
      logger.LogWarning("Reopen of CheckId={CheckId} timed out waiting for UserId={UserId}'s lock", checkId, userId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      return new UserBusyException(userId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Reopen failed for CheckId={CheckId}", checkId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<Dictionary<Guid, string>>> ListEvidence(List<Guid> checkIds, string proofKey)
  {
    try
    {
      var rows = await db.HabitEvidence.AsNoTracking()
        .Where(x => checkIds.Contains(x.CheckId) && x.ProofKey == proofKey)
        .Select(x => new { x.CheckId, x.ExternalId })
        .ToListAsync();
      // One evidence settles a check; a check never holds two of the same plugin.
      return rows.GroupBy(x => x.CheckId).ToDictionary(g => g.Key, g => g.First().ExternalId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListEvidence failed for ProofKey={ProofKey}", proofKey);
      throw;
    }
  }

  public async Task<Result<List<CheckEventPrincipal>>> ClaimEvents(int batchSize, int maxAttempts, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      // Claim atomically: FOR UPDATE SKIP LOCKED hands each event to one worker, and
      // pushing NextAttemptAtUtc out by the lease hides it from other workers meanwhile.
      var claimed = await db.CheckEvents
        .FromSqlRaw(@"
          UPDATE ""CheckEvents"" SET ""Attempts"" = ""Attempts"" + 1, ""NextAttemptAtUtc"" = {0}
          WHERE ""Id"" IN (
            SELECT ""Id"" FROM ""CheckEvents""
            WHERE ""DispatchedAtUtc"" IS NULL AND ""NextAttemptAtUtc"" <= {1} AND ""Attempts"" < {2}
            ORDER BY ""CreatedAtUtc""
            LIMIT {3}
            FOR UPDATE SKIP LOCKED
          )
          RETURNING *", now + ClaimLease, now, maxAttempts, batchSize)
        .AsNoTracking()
        .ToListAsync();
      return claimed.Select(x => x.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ClaimEvents failed");
      throw;
    }
  }

  public async Task<Result<bool>> HasDelivery(Guid eventId, string bindingId)
  {
    try
    {
      return await db.CheckEventDeliveries.AsNoTracking()
        .AnyAsync(x => x.EventId == eventId && x.BindingId == bindingId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "HasDelivery failed for EventId={EventId}", eventId);
      throw;
    }
  }

  public async Task<Result<bool>> RecordDelivery(Guid eventId, string bindingId)
  {
    try
    {
      var n = await db.Database.ExecuteSqlAsync($@"
        INSERT INTO ""CheckEventDeliveries"" (""Id"", ""EventId"", ""BindingId"", ""DeliveredAtUtc"")
        VALUES (gen_random_uuid(), {eventId}, {bindingId}, now())
        ON CONFLICT (""EventId"", ""BindingId"") DO NOTHING");
      return n > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "RecordDelivery failed for EventId={EventId}", eventId);
      throw;
    }
  }

  public async Task<Result<Unit>> MarkDispatched(Guid eventId, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      await db.CheckEvents.Where(x => x.Id == eventId)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.DispatchedAtUtc, now).SetProperty(x => x.LastError, (string?)null));
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "MarkDispatched failed for EventId={EventId}", eventId);
      throw;
    }
  }

  public async Task<Result<Unit>> MarkFailed(Guid eventId, string error, DateTime nextAttemptAtUtc)
  {
    try
    {
      var next = DateTime.SpecifyKind(nextAttemptAtUtc, DateTimeKind.Utc);
      var message = error.Length > 1024 ? error[..1024] : error;
      await db.CheckEvents.Where(x => x.Id == eventId)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptAtUtc, next).SetProperty(x => x.LastError, message));
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "MarkFailed failed for EventId={EventId}", eventId);
      throw;
    }
  }

  public async Task<Result<FailedExecutionRow?>> GetStakeForExecution(Guid executionId)
  {
    try
    {
      return await (from he in db.HabitExecutions
                    join hv in db.HabitVersions on he.HabitVersionId equals hv.Id
                    join h in db.Habits on hv.HabitId equals h.Id
                    where he.Id == executionId && he.Status == HabitExecutionStatusData.Failed
                    select new FailedExecutionRow(he.Id, h.UserId, hv.CharityId, hv.StakeCents, hv.StakeCurrency,
                      hv.RatioBasisPoints))
        .AsNoTracking()
        .FirstOrDefaultAsync();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetStakeForExecution failed for ExecutionId={ExecutionId}", executionId);
      throw;
    }
  }
}
