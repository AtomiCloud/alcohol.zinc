using App.Error.V1;
using App.Modules.Check.Data;
using App.Modules.Habit.Data;
using App.Modules.HabitVersion.Data;
using App.Modules.Routine.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Challenge;
using Domain.Check;
using Domain.Circle;
using Domain.Entitlement;
using Domain.Exceptions;
using Domain.Habit;
using Domain.Routine;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;
using NodaMoney;

namespace App.Modules.Challenge.Data;

public class ChallengeRepository(MainDbContext db, ILogger<ChallengeRepository> logger) : IChallengeRepository
{
  private static readonly int[] Holding =
    [(int)ParticipantStatus.Joined, (int)ParticipantStatus.Left, (int)ParticipantStatus.Removed];

  private IQueryable<ChallengeData> Full() => db.Challenges.AsNoTracking()
    .Include(c => c.Circle).Include(c => c.Host).Include(c => c.Participants).ThenInclude(p => p.User);

  public async Task<Result<ChallengePrincipal>> Create(CreateChallengeCommand command)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      await db.Database.LockUser(command.HostUserId);
      if (await CountSlots(db, command.HostUserId) >= command.Slots.Limit)
      {
        await tx.RollbackAsync();
        return new ChallengeException(ChallengeError.SlotsFull);
      }

      var data = command.Record.ToData(command.CircleId, command.HostUserId, command.JoinDeadlineUtc);
      db.Challenges.Add(data);
      await db.SaveChangesAsync();
      var habit = await AddHabit(db, command.HostUserId, data, command.HostHabit);
      if (habit.IsFailure())
      {
        await tx.RollbackAsync();
        db.ChangeTracker.Clear();
        return habit.FailureOrDefault();
      }

      var now = DateTime.UtcNow;
      db.ChallengeParticipants.Add(new ChallengeParticipantData
      {
        ChallengeId = data.Id, UserId = command.HostUserId, Status = (int)ParticipantStatus.Joined,
        HabitId = habit.Get(), Timezone = command.HostHabit.Timezone, JoinedAtUtc = now, InvitedAtUtc = now,
      });
      foreach (var u in command.TeamUserIds.Distinct().Where(u => u != command.HostUserId))
        db.ChallengeParticipants.Add(new ChallengeParticipantData
        {
          ChallengeId = data.Id, UserId = u, Status = (int)ParticipantStatus.Invited,
        });
      await db.SaveChangesAsync();
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return data.ToPrincipal();
    }
    catch (Exception e) when (UserLock.IsLockTimeout(e))
    {
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      return new UserBusyException(command.HostUserId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Create challenge failed for HostUserId={UserId}", command.HostUserId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<Domain.Challenge.Challenge?>> Get(Guid id)
  {
    try
    {
      var data = await Full().FirstOrDefaultAsync(c => c.Id == id);
      return data?.ToDomain();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get challenge failed for Id={Id}", id);
      throw;
    }
  }

  public async Task<Result<List<Domain.Challenge.Challenge>>> Search(ChallengeSearch search)
  {
    try
    {
      var query = Full().Where(c => db.CircleMembers.Any(m => m.CircleId == c.CircleId && m.UserId == search.UserId)
                                    || c.Participants.Any(p => p.UserId == search.UserId));
      if (search.CircleId is { } circleId) query = query.Where(c => c.CircleId == circleId);
      var data = await query.OrderByDescending(c => c.StartDate).ThenBy(c => c.Id)
        .Skip(search.Skip).Take(search.Limit).AsSplitQuery().ToListAsync();
      return data.Select(c => c.ToDomain()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Search challenges failed for UserId={UserId}", search.UserId);
      throw;
    }
  }

  public async Task<Result<List<string>>> AddInvited(Guid challengeId, List<string> userIds)
  {
    try
    {
      var existing = await db.ChallengeParticipants.AsNoTracking()
        .Where(p => p.ChallengeId == challengeId && userIds.Contains(p.UserId)).Select(p => p.UserId).ToListAsync();
      var added = userIds.Distinct().Except(existing).ToList();
      foreach (var u in added)
        db.ChallengeParticipants.Add(new ChallengeParticipantData
        {
          ChallengeId = challengeId, UserId = u, Status = (int)ParticipantStatus.Invited,
        });
      await db.SaveChangesAsync();
      db.ChangeTracker.Clear();
      return added;
    }
    catch (UniqueConstraintException)
    {
      // A racing invite added the same person: they are invited either way.
      db.ChangeTracker.Clear();
      return new List<string>();
    }
    catch (Exception e)
    {
      logger.LogError(e, "AddInvited failed for ChallengeId={ChallengeId}", challengeId);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<bool>> SetStatus(Guid challengeId, string userId, ParticipantStatus from,
    ParticipantStatus to)
  {
    try
    {
      return await db.ChallengeParticipants
        .Where(p => p.ChallengeId == challengeId && p.UserId == userId && p.Status == (int)from)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, (int)to)) > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "SetStatus failed for ChallengeId={ChallengeId} UserId={UserId}", challengeId, userId);
      throw;
    }
  }

  public async Task<Result<bool>> SetMuted(Guid challengeId, string userId, bool muted)
  {
    try
    {
      return await db.ChallengeParticipants
        .Where(p => p.ChallengeId == challengeId && p.UserId == userId && p.Status == (int)ParticipantStatus.Joined)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.Muted, muted)) > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "SetMuted failed for ChallengeId={ChallengeId} UserId={UserId}", challengeId, userId);
      throw;
    }
  }

  public async Task<Result<bool>> Withdraw(Guid challengeId, string userId)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.UtcNow;
      var p = await db.ChallengeParticipants.FirstOrDefaultAsync(x =>
        x.ChallengeId == challengeId && x.UserId == userId && x.Status == (int)ParticipantStatus.Joined);
      if (p == null)
      {
        await tx.RollbackAsync();
        return false;
      }

      p.Status = (int)ParticipantStatus.Withdrawn;
      p.SlotReleasedAtUtc = now;
      await db.SaveChangesAsync();
      if (p.HabitId is { } habitId) await DeleteHabits(db, [habitId], now);
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return true;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Withdraw failed for ChallengeId={ChallengeId} UserId={UserId}", challengeId, userId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<bool>> Cancel(Guid challengeId, DateTime nowUtc)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var changed = await db.Challenges
        .Where(c => c.Id == challengeId &&
                    (c.Status == (int)ChallengeStatus.Upcoming || c.Status == (int)ChallengeStatus.Active))
        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, (int)ChallengeStatus.Cancelled));
      if (changed == 0)
      {
        await tx.RollbackAsync();
        return false;
      }

      var habits = await db.ChallengeParticipants.Where(p => p.ChallengeId == challengeId && p.HabitId != null)
        .Select(p => p.HabitId!.Value).ToListAsync();
      await db.ChallengeParticipants.Where(p => p.ChallengeId == challengeId && p.SlotReleasedAtUtc == null)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.SlotReleasedAtUtc, now));
      await db.CircleInvites
        .Where(i => i.ChallengeId == challengeId && i.Status == (int)CircleInviteStatus.Pending)
        .ExecuteUpdateAsync(s => s.SetProperty(i => i.ChallengeId, (Guid?)null));
      await DeleteHabits(db, habits, now);
      await tx.CommitAsync();
      return true;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Cancel failed for ChallengeId={ChallengeId}", challengeId);
      await tx.RollbackAsync();
      throw;
    }
  }

  public async Task<Result<bool>> Activate(Guid challengeId)
  {
    try
    {
      return await db.Challenges
        .Where(c => c.Id == challengeId && c.Status == (int)ChallengeStatus.Upcoming)
        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, (int)ChallengeStatus.Active)) > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Activate failed for ChallengeId={ChallengeId}", challengeId);
      throw;
    }
  }

  public async Task<Result<List<Domain.Challenge.Challenge>>> ListDue(DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var data = await Full()
        .Where(c => (c.Status == (int)ChallengeStatus.Upcoming && c.JoinDeadlineUtc <= now) ||
                    c.Status == (int)ChallengeStatus.Active)
        .OrderBy(c => c.StartDate).AsSplitQuery().ToListAsync();
      return data.Select(c => c.ToDomain()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListDue challenges failed");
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
      {
        db.ChallengeDays.Add(new ChallengeDayData
        {
          ChallengeId = confirm.ChallengeId, Date = d.Date, Result = (int)d.Result, StreakAfter = d.StreakAfter,
          ConfirmedAtUtc = now,
        });
        foreach (var u in d.GraceUsedBy)
        {
          var date = d.Date;
          await db.ChallengeParticipants
            .Where(p => p.ChallengeId == confirm.ChallengeId && p.UserId == u && p.GraceUsedOn == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.GraceUsedOn, date));
        }
      }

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

  public async Task<Result<List<HeldSlot>>> ListHeldSlots(string? userId)
  {
    try
    {
      var query = from p in db.ChallengeParticipants
                  join c in db.Challenges on p.ChallengeId equals c.Id
                  join h in db.Habits on p.HabitId equals h.Id into hs
                  from h in hs.DefaultIfEmpty()
                  join b in db.ProofBindings on p.HabitId equals b.HabitId into bs
                  from b in bs.DefaultIfEmpty()
                  where p.SlotReleasedAtUtc == null && p.HabitId != null && Holding.Contains(p.Status)
                  select new
                  {
                    p.ChallengeId, p.UserId, p.HabitId, ChallengeStatus = c.Status, p.Status,
                    EndsOn = h == null ? null : h.EndsOn, p.Timezone, ProofKey = b == null ? null : b.PluginKey,
                    Pending = db.HabitChecks.Any(x => x.HabitId == p.HabitId && x.Status == HabitCheckStatusData.Pending)
                  };
      if (userId != null) query = query.Where(x => x.UserId == userId);
      var rows = await query.AsNoTracking().ToListAsync();
      return rows.Select(r => new HeldSlot(r.ChallengeId, r.UserId, r.HabitId, (ChallengeStatus)r.ChallengeStatus,
        (ParticipantStatus)r.Status, r.EndsOn, r.Timezone, r.ProofKey, r.Pending)).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListHeldSlots failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<int>> ReleaseSlots(List<(Guid ChallengeId, string UserId)> slots, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var released = 0;
      foreach (var (challengeId, userId) in slots)
        released += await db.ChallengeParticipants
          .Where(p => p.ChallengeId == challengeId && p.UserId == userId && p.SlotReleasedAtUtc == null)
          .ExecuteUpdateAsync(s => s.SetProperty(p => p.SlotReleasedAtUtc, now));
      return released;
    }
    catch (Exception e)
    {
      logger.LogError(e, "ReleaseSlots failed for {Count} slots", slots.Count);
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

  // Slots the user holds now; counted under the user's lock before taking one more.
  internal static Task<int> CountSlots(MainDbContext db, string userId) =>
    db.ChallengeParticipants.CountAsync(p =>
      p.UserId == userId && p.HabitId != null && p.SlotReleasedAtUtc == null && Holding.Contains(p.Status));

  // The member's challenge habit: its own one-habit routine, the shared task and days, and checks
  // only from the start to the end date in the locked timezone.
  internal static async Task<Result<Guid>> AddHabit(MainDbContext db, string userId, ChallengeData challenge,
    ChallengeHabitChoice choice)
  {
    if (choice.Stake > 0 && choice.CharityId is { } charityId &&
        !await db.Charities.AnyAsync(c => c.Id == charityId && c.DeletedAt == null))
      return new InvalidRequestException("CharityId", $"Charity {charityId} is not available");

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
      StartsOn = challenge.StartDate,
      EndsOn = challenge.StartDate.AddDays(7 * challenge.Weeks - 1),
    };
    db.Habits.Add(habit);
    db.HabitVersions.Add(new HabitVersionRecord
    {
      CharityId = choice.Stake > 0 ? choice.CharityId : null,
      Task = challenge.Task,
      DaysOfWeek = challenge.DaysOfWeek,
      HabitTime = choice.HabitTime,
      NotificationTime = choice.NotificationTime,
      Stake = new Money(choice.Stake, Currency.FromCode("USD")),
      Ratio = 1.0m,
      Timezone = choice.Timezone,
    }.ToData(habit.Id, 1));
    await db.SaveChangesAsync();
    return habit.Id;
  }

  // Soft-deletes challenge habits and drops their open checks (they never started or the challenge
  // was cancelled).
  internal static async Task DeleteHabits(MainDbContext db, List<Guid> habitIds, DateTime now)
  {
    if (habitIds.Count == 0) return;
    await db.Habits.Where(h => habitIds.Contains(h.Id) && h.DeletedAt == null)
      .ExecuteUpdateAsync(s => s.SetProperty(h => h.DeletedAt, now));
    await db.HabitChecks.Where(c => habitIds.Contains(c.HabitId) && c.Status == HabitCheckStatusData.Pending)
      .ExecuteDeleteAsync();
  }
}
