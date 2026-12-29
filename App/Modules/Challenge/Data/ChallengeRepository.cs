using App.Modules.Check.Data;
using App.Modules.Habit.Data;
using App.Modules.HabitVersion.Data;
using App.Modules.Proof.Data;
using App.Modules.Routine.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Challenge;
using Domain.Check;
using Domain.Exceptions;
using Domain.Habit;
using Domain.Routine;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NodaMoney;

namespace App.Modules.Challenge.Data;

public class ChallengeRepository(MainDbContext db, ILogger<ChallengeRepository> logger) : IChallengeRepository
{
  public static readonly TimeSpan PushRetention = TimeSpan.FromDays(30);

  // How long a worker owns a claimed push: covers composing it and FCM's slowest answer.
  public static readonly TimeSpan PushLease = TimeSpan.FromMinutes(5);

  // Not sent by this worker: the person's lock was busy, or another worker took the claim over.
  private static readonly PushDecision Skipped = new(false, false, null);

  // From the clock, not just the caller's time: a tick's nowUtc is from its start, minutes ago.
  private static DateTime LeaseEnd(DateTime nowUtc) =>
    DateTime.SpecifyKind((nowUtc > DateTime.UtcNow ? nowUtc : DateTime.UtcNow) + PushLease, DateTimeKind.Utc);

  // The push, only while this worker's claim on it holds and it is still pending.
  private IQueryable<QuestPushData> Mine(QuestPushPrincipal push) => db.QuestPushes.Where(p =>
    p.Id == push.Id && p.ClaimToken == push.ClaimToken && p.Status == (int)QuestPushStatus.Pending);

  private IQueryable<ChallengeData> Full() => db.Challenges.AsNoTracking()
    .Include(c => c.Host).Include(c => c.Participants).ThenInclude(p => p.User);

  public async Task<Result<ChallengePrincipal>> Create(string hostUserId, ChallengeRecord record, string hostTimezone,
    DateTime nowUtc)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var data = record.ToData(hostUserId);
      data.CreatedAtUtc = now;
      db.Challenges.Add(data);
      await db.SaveChangesAsync();
      db.ChallengeParticipants.Add(new ChallengeParticipantData
      {
        ChallengeId = data.Id, UserId = hostUserId, Status = (int)ParticipantStatus.Joined, Timezone = hostTimezone,
        JoinedAtUtc = now,
      });
      await db.SaveChangesAsync();
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Create quest failed for HostUserId={UserId}", hostUserId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<Domain.Challenge.Challenge?>> Get(Guid id)
  {
    try
    {
      var data = await Full().AsSplitQuery().FirstOrDefaultAsync(c => c.Id == id);
      return data?.ToDomain();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get quest failed for Id={Id}", id);
      throw;
    }
  }

  public async Task<Result<List<Domain.Challenge.Challenge>>> Search(ChallengeSearch search)
  {
    try
    {
      int[] showing = [(int)ParticipantStatus.Joined, (int)ParticipantStatus.Asked];
      var data = await Full()
        .Where(c => c.Status != (int)ChallengeStatus.Cancelled && c.NextId == null &&
                    c.Participants.Any(p => p.UserId == search.UserId && showing.Contains(p.Status)))
        .OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
        .Skip(search.Skip).Take(search.Limit).AsSplitQuery().ToListAsync();
      return data.Select(c => c.ToDomain()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Search quests failed for UserId={UserId}", search.UserId);
      throw;
    }
  }

  public async Task<Result<bool>> UpdateRecord(Guid id, ChallengeRecord record)
  {
    try
    {
      var data = await db.Challenges.FirstOrDefaultAsync(c => c.Id == id);
      if (data == null) return false;
      data.ToData(record);
      await db.SaveChangesAsync();
      db.ChangeTracker.Clear();
      return true;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Update quest failed for Id={Id}", id);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<JoinOutcome>> Join(JoinCommand command)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.SpecifyKind(command.NowUtc, DateTimeKind.Utc);
      await Lock(command.ChallengeId);
      var c = await db.Challenges.Include(x => x.Participants).FirstOrDefaultAsync(x => x.Id == command.ChallengeId);
      if (c == null)
        return await Fail(tx, new NotFoundException("Quest not found", typeof(ChallengePrincipal),
          command.ChallengeId.ToString()));
      var p = c.Participants.FirstOrDefault(x => x.UserId == command.UserId);
      if (p is { Status: (int)ParticipantStatus.Joined })
      {
        // A retry: the same result, no second habit.
        await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        return new JoinOutcome(c.Id, ParticipantStatus.Joined, p.HabitId, false);
      }

      if (command.RequireAsked && p?.Status != (int)ParticipantStatus.Asked)
        return await Fail(tx, new NotFoundException("Request not found", typeof(ChallengePrincipal), command.UserId));
      if (c.Status is (int)ChallengeStatus.Ended or (int)ChallengeStatus.Cancelled)
        return await Fail(tx, new ChallengeException(ChallengeError.JoinClosed));
      if (c.Participants.Count(x => x.Status == (int)ParticipantStatus.Joined) >= ChallengeRules.MaxMembers)
        return await Fail(tx, new ChallengeException(ChallengeError.QuestFull));

      if (p == null)
      {
        p = new ChallengeParticipantData
        {
          ChallengeId = c.Id, UserId = command.UserId, Timezone = command.Timezone,
        };
        db.ChallengeParticipants.Add(p);
      }

      p.Timezone = command.Timezone;
      p.InvitedByUserId = command.InvitedByUserId ?? p.InvitedByUserId;
      p.ShareDone = command.ShareDone ?? p.ShareDone;
      p.JoinedAtUtc = now;
      p.LeftOn = null;
      if (command.Ask)
      {
        p.Status = (int)ParticipantStatus.Asked;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        db.ChangeTracker.Clear();
        return new JoinOutcome(c.Id, ParticipantStatus.Asked, null, false);
      }

      var started = false;
      if (c.Status == (int)ChallengeStatus.Waiting && command.UserId != c.HostUserId)
      {
        // The first friend starts the quest on the host's today; goal and length lock now.
        var host = c.Participants.First(x => x.UserId == c.HostUserId);
        c.StartDate = CheckWindow.LocalDate(now, CheckWindow.Resolve(host.Timezone));
        c.Status = (int)ChallengeStatus.Active;
        host.StartsOn = c.StartDate;
        host.HabitId = await AddHabit(c, host.UserId, host.Timezone, c.StartDate.Value);
        started = true;
      }

      var start = c.StartDate!.Value;
      var today = CheckWindow.LocalDate(now, CheckWindow.Resolve(command.Timezone));
      var startsOn = today > start ? today : start;
      if (startsOn > start.AddDays(c.LengthDays - 1))
        return await Fail(tx, new ChallengeException(ChallengeError.JoinClosed));
      p.Status = (int)ParticipantStatus.Joined;
      p.StartsOn = startsOn;
      p.HabitId = await AddHabit(c, command.UserId, command.Timezone, startsOn);
      await db.SaveChangesAsync();
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return new JoinOutcome(c.Id, ParticipantStatus.Joined, p.HabitId, started);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Join quest failed for UserId={UserId} ChallengeId={ChallengeId}", command.UserId,
        command.ChallengeId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<bool>> Decline(Guid challengeId, string userId)
  {
    try
    {
      return await db.ChallengeParticipants
        .Where(p => p.ChallengeId == challengeId && p.UserId == userId && p.Status == (int)ParticipantStatus.Asked)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, (int)ParticipantStatus.Declined)) > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Decline failed for ChallengeId={ChallengeId}", challengeId);
      throw;
    }
  }

  public async Task<Result<bool>> UpdateMember(Guid challengeId, string userId, ChallengeParticipantRecord record)
  {
    try
    {
      var p = await db.ChallengeParticipants.FirstOrDefaultAsync(x =>
        x.ChallengeId == challengeId && x.UserId == userId && x.Status == (int)ParticipantStatus.Joined);
      if (p == null) return false;
      p.ToData(record);
      await db.SaveChangesAsync();
      db.ChangeTracker.Clear();
      return true;
    }
    catch (Exception e)
    {
      logger.LogError(e, "UpdateMember failed for ChallengeId={ChallengeId}", challengeId);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<bool>> Leave(Guid challengeId, string userId, DateTime nowUtc)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      await Lock(challengeId);
      var c = await db.Challenges.Include(x => x.Participants).FirstOrDefaultAsync(x => x.Id == challengeId);
      var p = c?.Participants.FirstOrDefault(x => x.UserId == userId && x.Status == (int)ParticipantStatus.Joined);
      if (c == null || p == null)
      {
        await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        return false;
      }

      p.Status = (int)ParticipantStatus.Left;
      p.LeftOn = CheckWindow.LocalDate(now, CheckWindow.Resolve(p.Timezone));
      var rest = c.Participants.Where(x => x.Status == (int)ParticipantStatus.Joined).OrderBy(x => x.JoinedAtUtc).ToList();
      if (rest.Count == 0)
        c.Status = c.Status == (int)ChallengeStatus.Waiting ? (int)ChallengeStatus.Cancelled : (int)ChallengeStatus.Ended;
      else if (c.HostUserId == userId) c.HostUserId = rest[0].UserId;
      await db.SaveChangesAsync();
      if (p.HabitId is { } habitId) await DeleteHabits([habitId], now);
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return true;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Leave failed for ChallengeId={ChallengeId}", challengeId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<bool>> Cancel(Guid challengeId)
  {
    try
    {
      return await db.Challenges
        .Where(c => c.Id == challengeId && c.Status == (int)ChallengeStatus.Waiting)
        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, (int)ChallengeStatus.Cancelled)) > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Cancel failed for ChallengeId={ChallengeId}", challengeId);
      throw;
    }
  }

  public async Task<Result<Guid>> GoAgain(Guid fromId, DateOnly start, DateTime nowUtc)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      await Lock(fromId);
      var from = await db.Challenges.Include(x => x.Participants).FirstAsync(x => x.Id == fromId);
      if (from.NextId is { } existing)
      {
        await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        return existing;
      }

      var members = from.Participants.Where(x => x.Status == (int)ParticipantStatus.Joined).OrderBy(x => x.JoinedAtUtc)
        .ToList();
      var next = from.ToRecord().ToData(members.Any(m => m.UserId == from.HostUserId)
        ? from.HostUserId
        : members[0].UserId);
      next.Status = (int)ChallengeStatus.Active;
      next.StartDate = start;
      next.CurrentStreak = from.CurrentStreak;
      next.BestStreak = from.BestStreak;
      next.PreviousId = from.Id;
      next.CreatedAtUtc = now;
      db.Challenges.Add(next);
      await db.SaveChangesAsync();

      foreach (var m in members)
      {
        var habitId = await AddHabit(next, m.UserId, m.Timezone, start);
        db.ChallengeParticipants.Add(new ChallengeParticipantData
        {
          ChallengeId = next.Id, UserId = m.UserId, Status = (int)ParticipantStatus.Joined, Timezone = m.Timezone,
          HabitId = habitId, StartsOn = start, JoinedAtUtc = m.JoinedAtUtc, Muted = m.Muted, ShareDone = m.ShareDone,
          OwnGoal = m.OwnGoal, InvitedByUserId = m.InvitedByUserId,
        });
        // The same proof (NFC tag, Strava tick) as before.
        if (m.HabitId is { } old &&
            await db.ProofBindings.AsNoTracking().FirstOrDefaultAsync(b => b.HabitId == old) is { } binding)
          db.ProofBindings.Add(new ProofBindingData
          {
            HabitId = habitId, PluginKey = binding.PluginKey, PluginVersion = binding.PluginVersion,
            Settings = binding.Settings,
          });
      }

      from.NextId = next.Id;
      await db.SaveChangesAsync();
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return next.Id;
    }
    catch (Exception e)
    {
      logger.LogError(e, "GoAgain failed for ChallengeId={ChallengeId}", fromId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<List<Domain.Challenge.Challenge>>> ListLive()
  {
    try
    {
      var data = await Full()
        .Where(c => c.Status == (int)ChallengeStatus.Waiting || c.Status == (int)ChallengeStatus.Active)
        .OrderBy(c => c.CreatedAtUtc).AsSplitQuery().ToListAsync();
      return data.Select(c => c.ToDomain()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListLive quests failed");
      throw;
    }
  }

  public async Task<Result<List<ChallengeCheck>>> ListChecks(List<Guid> habitIds, DateOnly fromDate, DateOnly toDate)
  {
    try
    {
      var rows = await (from c in db.HabitChecks
                        join b in db.ProofBindings on c.HabitId equals b.HabitId into bs
                        from b in bs.DefaultIfEmpty()
                        where habitIds.Contains(c.HabitId) && c.LocalDate >= fromDate && c.LocalDate <= toDate
                        select new { Check = c, ProofKey = b == null ? null : b.PluginKey })
        .AsNoTracking().ToListAsync();
      return rows.Select(r =>
      {
        var p = r.Check.ToPrincipal();
        return new ChallengeCheck(p.HabitId, p.Record.LocalDate, p.Record.Status, p.Record.OpensAtUtc,
          p.Record.DeadlineUtc, r.ProofKey);
      }).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListChecks failed for {Count} habits", habitIds.Count);
      throw;
    }
  }

  public async Task<Result<bool>> Confirm(ConfirmDays confirm, DateTime nowUtc)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var first = confirm.Days.Min(d => d.Date);
      // Optimistic: only the worker that still sees the dates unconfirmed writes them.
      var changed = await db.Challenges
        .Where(c => c.Id == confirm.ChallengeId && (c.ConfirmedThrough == null || c.ConfirmedThrough < first))
        .ExecuteUpdateAsync(s => s
          .SetProperty(c => c.CurrentStreak, confirm.Streak.Current)
          .SetProperty(c => c.BestStreak, confirm.Streak.Best)
          .SetProperty(c => c.ConfirmedThrough, confirm.Streak.ConfirmedThrough)
          .SetProperty(c => c.Status, (int)confirm.Status));
      if (changed == 0)
      {
        await tx.RollbackAsync();
        return false;
      }

      foreach (var d in confirm.Days)
        db.ChallengeDays.Add(new ChallengeDayData
        {
          ChallengeId = confirm.ChallengeId, Date = d.Date, Result = (int)d.Result, StreakAfter = d.StreakAfter,
          GraceUsed = d.GraceUsed, ConfirmedAtUtc = now,
        });
      await db.SaveChangesAsync();
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return true;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Confirm failed for ChallengeId={ChallengeId}", confirm.ChallengeId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<List<ChallengeDayPrincipal>>> ListDays(Guid challengeId)
  {
    try
    {
      var data = await db.ChallengeDays.AsNoTracking().Where(d => d.ChallengeId == challengeId)
        .OrderBy(d => d.Date).ToListAsync();
      return data.Select(d => d.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListDays failed for ChallengeId={ChallengeId}", challengeId);
      throw;
    }
  }

  public async Task<Result<bool>> CreateNudge(ChallengeNudgePrincipal nudge)
  {
    var data = nudge.ToData();
    try
    {
      db.ChallengeNudges.Add(data);
      await db.SaveChangesAsync();
      return true;
    }
    catch (UniqueConstraintException)
    {
      // Someone nudged them first (two senders at once): only one nudge per person per date.
      return false;
    }
    catch (Exception e)
    {
      logger.LogError(e, "CreateNudge failed for ChallengeId={ChallengeId}", nudge.ChallengeId);
      throw;
    }
    finally
    {
      db.Entry(data).State = EntityState.Detached;
    }
  }

  public async Task<Result<List<ChallengeNudgePrincipal>>> ListNudges(Guid challengeId, DateOnly from, DateOnly to)
  {
    try
    {
      var data = await db.ChallengeNudges.AsNoTracking()
        .Where(n => n.ChallengeId == challengeId && n.Date >= from && n.Date <= to).ToListAsync();
      return data.Select(n => n.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListNudges failed for ChallengeId={ChallengeId}", challengeId);
      throw;
    }
  }

  public async Task<Result<Domain.Challenge.Challenge?>> GetByHabit(Guid habitId)
  {
    try
    {
      var challengeId = await db.Habits.AsNoTracking().Where(h => h.Id == habitId)
        .Select(h => h.ChallengeId).FirstOrDefaultAsync();
      if (challengeId is not { } id) return (Domain.Challenge.Challenge?)null;
      return await Get(id);
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetByHabit failed for HabitId={HabitId}", habitId);
      throw;
    }
  }

  public async Task<Result<ChallengeLinkPrincipal?>> GetLiveLink(Guid challengeId, string userId, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var data = await db.ChallengeLinks.AsNoTracking()
        .Where(l => l.ChallengeId == challengeId && l.UserId == userId && l.ExpiresAtUtc > now)
        .OrderByDescending(l => l.CreatedAtUtc).FirstOrDefaultAsync();
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetLiveLink failed for ChallengeId={ChallengeId}", challengeId);
      throw;
    }
  }

  public async Task<Result<ChallengeLinkPrincipal>> CreateLink(ChallengeLinkPrincipal link)
  {
    try
    {
      var data = link.ToData();
      db.ChallengeLinks.Add(data);
      await db.SaveChangesAsync();
      db.ChangeTracker.Clear();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "CreateLink failed for ChallengeId={ChallengeId}", link.ChallengeId);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<ChallengeLinkPrincipal?>> GetLink(string code)
  {
    try
    {
      return (await db.ChallengeLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Code == code))?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetLink failed");
      throw;
    }
  }

  public async Task<Result<(ChallengeAskPrincipal Ask, bool New)>> UpsertAsk(ChallengeAskRecord record)
  {
    for (var attempt = 0; ; attempt++)
    {
      try
      {
        var data = await db.ChallengeAsks
          .FirstOrDefaultAsync(a => a.ChallengeId == record.ChallengeId && a.ToUserId == record.ToUserId);
        // New unless it was still pending and live.
        var isNew = data == null || data.Status != (int)AskStatus.Pending ||
                    data.ExpiresAtUtc <= DateTime.SpecifyKind(record.AskedAtUtc, DateTimeKind.Utc);
        if (data == null) db.ChallengeAsks.Add(data = record.ToData());
        else data.ToData(record);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (data.ToPrincipal(), isNew);
      }
      catch (UniqueConstraintException) when (attempt == 0)
      {
        db.ChangeTracker.Clear(); // asked at the same moment by someone else: update theirs
      }
      catch (Exception e)
      {
        logger.LogError(e, "UpsertAsk failed for ChallengeId={ChallengeId}", record.ChallengeId);
        db.ChangeTracker.Clear();
        throw;
      }
    }
  }

  public async Task<Result<List<ChallengeAskPrincipal>>> ListAsks(string toUserId, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var data = await db.ChallengeAsks.AsNoTracking()
        .Where(a => a.ToUserId == toUserId && a.Status == (int)AskStatus.Pending && a.ExpiresAtUtc > now)
        .OrderByDescending(a => a.AskedAtUtc).Take(ChallengeRules.MaxAsksAtOnce).ToListAsync();
      return data.Select(a => a.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListAsks failed for UserId={UserId}", toUserId);
      throw;
    }
  }

  public async Task<Result<bool>> SetAskStatus(Guid askId, string toUserId, AskStatus status)
  {
    try
    {
      var changed = await db.ChallengeAsks.Where(a => a.Id == askId && a.ToUserId == toUserId)
        .ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, (int)status));
      return changed > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "SetAskStatus failed for AskId={AskId}", askId);
      throw;
    }
  }

  public async Task<Result<QuestPushPrincipal?>> EnqueuePush(QuestPushRecord record, DateTime? claimAtUtc = null)
  {
    var data = record.ToData();
    if (claimAtUtc is { } claimAt)
    {
      data.ClaimedUntilUtc = LeaseEnd(claimAt);
      data.ClaimToken = Guid.NewGuid();
    }
    try
    {
      db.QuestPushes.Add(data);
      await db.SaveChangesAsync();
      return data.ToPrincipal();
    }
    catch (UniqueConstraintException)
    {
      return (QuestPushPrincipal?)null; // already queued or sent
    }
    catch (Exception e)
    {
      logger.LogError(e, "EnqueuePush failed for Kind={Kind}", record.Kind);
      throw;
    }
    finally
    {
      db.Entry(data).State = EntityState.Detached;
    }
  }

  public async Task<Result<List<QuestPushPrincipal>>> ClaimDuePushes(DateTime nowUtc, int limit)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      // Claim and return in one statement; SKIP LOCKED hands each push to one worker across pods.
      var claimed = await db.QuestPushes
        .FromSqlRaw(@"
          UPDATE ""QuestPushes"" SET ""ClaimedUntilUtc"" = {0}, ""ClaimToken"" = {4}
          WHERE ""Id"" IN (
            SELECT ""Id"" FROM ""QuestPushes""
            WHERE ""Status"" = {1} AND ""NotBeforeUtc"" <= {2}
              AND (""ClaimedUntilUtc"" IS NULL OR ""ClaimedUntilUtc"" < {2})
            ORDER BY ""NotBeforeUtc""
            LIMIT {3}
            FOR UPDATE SKIP LOCKED
          )
          RETURNING *",
          LeaseEnd(now), (int)QuestPushStatus.Pending, now, limit, Guid.NewGuid())
        .AsNoTracking().ToListAsync();
      return claimed.OrderBy(p => p.NotBeforeUtc).Select(p => p.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ClaimDuePushes failed");
      throw;
    }
  }

  public async Task<Result<PushDecision>> DecidePush(QuestPushPrincipal push, DateTime nowUtc, DateTime sinceUtc,
    Func<IReadOnlyCollection<DateTime>, PushDecision> decide)
  {
    var userId = push.Record.UserId;
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var since = DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc);
      await using var tx = await db.Database.BeginTransactionAsync();
      await db.Database.LockUser(userId);
      var buzzes = (await db.QuestPushes.AsNoTracking()
          .Where(p => p.UserId == userId && p.Id != push.Id && p.Buzzed && p.SentAtUtc >= since)
          .Select(p => p.SentAtUtc!.Value).ToListAsync())
        .Select(t => DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToList();
      var decision = decide(buzzes);
      var mine = Mine(push);
      int changed;
      if (!decision.Send)
      {
        var wait = DateTime.SpecifyKind(decision.WaitUntilUtc!.Value, DateTimeKind.Utc);
        changed = await mine.ExecuteUpdateAsync(s => s
          .SetProperty(p => p.NotBeforeUtc, wait)
          .SetProperty(p => p.ClaimedUntilUtc, (DateTime?)null)
          .SetProperty(p => p.ClaimToken, (Guid?)null)
          .SetProperty(p => p.Buzzed, false)
          .SetProperty(p => p.SentAtUtc, (DateTime?)null));
      }
      else
      {
        // The lease now only has to cover this one send.
        var lease = LeaseEnd(now);
        changed = await mine.ExecuteUpdateAsync(s => s
          .SetProperty(p => p.ClaimedUntilUtc, lease)
          .SetProperty(p => p.Buzzed, decision.Buzz)
          .SetProperty(p => p.SentAtUtc, decision.Buzz ? now : null));
      }

      if (changed == 0)
      {
        // Our lease ran out and another worker claimed it (or it is already done): that worker sends it.
        await tx.RollbackAsync();
        logger.LogInformation("Push {PushId} skipped: its claim was taken over", push.Id);
        return Skipped;
      }

      await tx.CommitAsync();
      return decision;
    }
    catch (Exception e) when (UserLock.IsLockTimeout(e))
    {
      logger.LogInformation("Push {PushId} waits: UserId={UserId} is busy", push.Id, userId);
      return Skipped;
    }
    catch (Exception e)
    {
      logger.LogError(e, "DecidePush failed for Id={Id}", push.Id);
      throw;
    }
  }

  public async Task<Result<Unit>> MarkPush(QuestPushPrincipal push, QuestPushStatus status, bool buzzed, DateTime atUtc)
  {
    try
    {
      var at = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
      await Mine(push).ExecuteUpdateAsync(s => s
        .SetProperty(p => p.Status, (int)status)
        .SetProperty(p => p.Buzzed, buzzed)
        .SetProperty(p => p.ClaimedUntilUtc, (DateTime?)null)
        .SetProperty(p => p.ClaimToken, (Guid?)null)
        .SetProperty(p => p.SentAtUtc, status == QuestPushStatus.Sent ? at : null));
      // Old pushes only matter for today's buzz count.
      var old = at - PushRetention;
      await db.QuestPushes.Where(p => p.Status != (int)QuestPushStatus.Pending && p.NotBeforeUtc < old)
        .ExecuteDeleteAsync();
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "MarkPush failed for Id={Id}", push.Id);
      throw;
    }
  }

  public async Task<Result<Unit>> RetryPush(QuestPushPrincipal push, DateTime notBeforeUtc)
  {
    try
    {
      var at = DateTime.SpecifyKind(notBeforeUtc, DateTimeKind.Utc);
      await Mine(push).ExecuteUpdateAsync(s => s
        .SetProperty(p => p.NotBeforeUtc, at)
        .SetProperty(p => p.Retries, p => p.Retries + 1)
        .SetProperty(p => p.ClaimedUntilUtc, (DateTime?)null)
        .SetProperty(p => p.ClaimToken, (Guid?)null)
        .SetProperty(p => p.Buzzed, false)
        .SetProperty(p => p.SentAtUtc, (DateTime?)null));
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "RetryPush failed for Id={Id}", push.Id);
      throw;
    }
  }

  public async Task<Result<Dictionary<string, string>>> ListTimezones(List<string> userIds)
  {
    try
    {
      return await db.Configurations.AsNoTracking().Where(c => userIds.Contains(c.UserId))
        .ToDictionaryAsync(c => c.UserId, c => c.Timezone);
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListTimezones failed");
      throw;
    }
  }

  // Serialises joins, leaves and go again on one quest (its 20 places, its start).
  private Task Lock(Guid challengeId) =>
    db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"challenge:" + challengeId}, 0))");

  private async Task<Result<JoinOutcome>> Fail(IDbContextTransaction tx, Exception e)
  {
    await tx.RollbackAsync();
    db.ChangeTracker.Clear();
    return e;
  }

  // The member's quest habit: its own one-habit routine, the shared task and days, no stake, and
  // checks only from startsOn to the quest's last date in the member's locked timezone.
  private async Task<Guid> AddHabit(ChallengeData challenge, string userId, string timezone, DateOnly startsOn)
  {
    var routine = new RoutineRecord { Name = challenge.Task }.ToData(userId);
    db.Routines.Add(routine);
    var lastSortOrder = await db.Habits.Where(h => h.UserId == userId && h.DeletedAt == null)
      .MaxAsync(h => (int?)h.SortOrder);
    var habit = new HabitData
    {
      UserId = userId,
      Version = 1,
      Enabled = true,
      RoutineId = routine.Id,
      SortOrder = lastSortOrder + 1 ?? 0,
      ChallengeId = challenge.Id,
      StartsOn = startsOn,
      EndsOn = challenge.StartDate!.Value.AddDays(challenge.LengthDays - 1),
      PictureKey = challenge.Cover,
    };
    db.Habits.Add(habit);
    db.HabitVersions.Add(new HabitVersionRecord
    {
      CharityId = null,
      Task = challenge.Task,
      DaysOfWeek = challenge.DaysOfWeek,
      Stake = new Money(0m, Currency.FromCode("USD")),
      Ratio = 1.0m,
      Timezone = timezone,
    }.ToData(habit.Id, 1));
    await db.SaveChangesAsync();
    return habit.Id;
  }

  // Soft-deletes quest habits and drops their open checks.
  private async Task DeleteHabits(List<Guid> habitIds, DateTime now)
  {
    if (habitIds.Count == 0) return;
    await db.Habits.Where(h => habitIds.Contains(h.Id) && h.DeletedAt == null)
      .ExecuteUpdateAsync(s => s.SetProperty(h => h.DeletedAt, now));
    await db.HabitChecks.Where(c => habitIds.Contains(c.HabitId) && c.Status == HabitCheckStatusData.Pending)
      .ExecuteDeleteAsync();
  }
}
