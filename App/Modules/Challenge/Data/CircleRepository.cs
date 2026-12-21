using App.StartUp.Database;
using CSharp_Result;
using Domain.Challenge;
using Domain.Circle;
using Domain.Exceptions;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Challenge.Data;

public class CircleRepository(MainDbContext db, ILogger<CircleRepository> logger) : ICircleRepository
{
  private IQueryable<CircleData> Full() => db.Circles.AsNoTracking()
    .Where(c => c.ArchivedAtUtc == null)
    .Include(c => c.Owner).Include(c => c.Members).ThenInclude(m => m.User);

  private IQueryable<CircleInviteData> Invites() => db.CircleInvites.AsNoTracking()
    .Include(i => i.Circle).Include(i => i.Inviter).Include(i => i.Invitee);

  public async Task<Result<CirclePrincipal>> Create(string ownerUserId, CircleRecord record)
  {
    try
    {
      var data = record.ToData(ownerUserId);
      db.Circles.Add(data);
      db.CircleMembers.Add(new CircleMemberData { CircleId = data.Id, UserId = ownerUserId });
      await db.SaveChangesAsync();
      db.ChangeTracker.Clear();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Create circle failed for OwnerUserId={UserId}", ownerUserId);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<Circle?>> Get(Guid id)
  {
    try
    {
      return (await Full().FirstOrDefaultAsync(c => c.Id == id))?.ToDomain();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get circle failed for Id={Id}", id);
      throw;
    }
  }

  public async Task<Result<List<Circle>>> Search(CircleSearch search)
  {
    try
    {
      var data = await Full().Where(c => c.Members.Any(m => m.UserId == search.UserId))
        .OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
        .Skip(search.Skip).Take(search.Limit).AsSplitQuery().ToListAsync();
      return data.Select(c => c.ToDomain()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Search circles failed for UserId={UserId}", search.UserId);
      throw;
    }
  }

  public async Task<Result<CirclePrincipal?>> Update(Guid id, CircleRecord record)
  {
    try
    {
      var data = await db.Circles.FirstOrDefaultAsync(c => c.Id == id && c.ArchivedAtUtc == null);
      if (data == null) return (CirclePrincipal?)null;
      data.ToData(record);
      await db.SaveChangesAsync();
      db.ChangeTracker.Clear();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Update circle failed for Id={Id}", id);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<List<CircleInvite>>> CreateInvites(Guid circleId, string inviterUserId,
    List<CircleInviteRecord> records, DateTime expiresAtUtc)
  {
    var expires = DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc);
    var now = DateTime.UtcNow;
    var ids = new List<Guid>();
    foreach (var r in records)
    {
      try
      {
        var skip = await db.CircleMembers.AnyAsync(m => m.CircleId == circleId && m.UserId == r.InviteeUserId);
        if (skip) continue;
        // An expired pending invite gives way to the new one.
        await db.CircleInvites
          .Where(i => i.CircleId == circleId && i.InviteeUserId == r.InviteeUserId &&
                      i.Status == (int)CircleInviteStatus.Pending && i.ExpiresAtUtc <= now)
          .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, (int)CircleInviteStatus.Cancelled)
            .SetProperty(i => i.ResolvedAtUtc, now));
        var data = r.ToData(circleId, inviterUserId, expires);
        db.CircleInvites.Add(data);
        await db.SaveChangesAsync();
        ids.Add(data.Id);
      }
      catch (UniqueConstraintException)
      {
        // Already invited and still pending: no duplicate.
      }
      catch (Exception e)
      {
        logger.LogError(e, "Create invite failed for CircleId={CircleId} Invitee={UserId}", circleId, r.InviteeUserId);
        db.ChangeTracker.Clear();
        throw;
      }
      finally
      {
        db.ChangeTracker.Clear();
      }
    }

    var created = await Invites().Where(i => ids.Contains(i.Id)).ToListAsync();
    return created.Select(i => i.ToDomain()).ToList();
  }

  public async Task<Result<CircleInvite?>> GetInvite(Guid inviteId)
  {
    try
    {
      return (await Invites().FirstOrDefaultAsync(i => i.Id == inviteId))?.ToDomain();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetInvite failed for Id={Id}", inviteId);
      throw;
    }
  }

  public async Task<Result<List<CircleInvite>>> ListPendingInvites(string? inviteeUserId, Guid? circleId,
    DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var query = Invites().Where(i => i.Status == (int)CircleInviteStatus.Pending && i.ExpiresAtUtc > now &&
                                       i.Circle!.ArchivedAtUtc == null);
      if (inviteeUserId != null) query = query.Where(i => i.InviteeUserId == inviteeUserId);
      if (circleId != null) query = query.Where(i => i.CircleId == circleId);
      var data = await query.OrderByDescending(i => i.CreatedAtUtc).ThenBy(i => i.Id).Take(100).ToListAsync();
      return data.Select(i => i.ToDomain()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListPendingInvites failed for UserId={UserId} CircleId={CircleId}", inviteeUserId, circleId);
      throw;
    }
  }

  public async Task<Result<bool>> ResolveInvite(Guid inviteId, CircleInviteStatus status)
  {
    try
    {
      var now = DateTime.UtcNow;
      return await db.CircleInvites.Where(i => i.Id == inviteId && i.Status == (int)CircleInviteStatus.Pending)
        .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, (int)status).SetProperty(i => i.ResolvedAtUtc, now)) > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "ResolveInvite failed for Id={Id}", inviteId);
      throw;
    }
  }

  public async Task<Result<CircleLinkPrincipal?>> GetLiveLink(Guid circleId, Guid? challengeId, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      var data = await db.CircleLinks.AsNoTracking()
        .Where(l => l.CircleId == circleId && l.ChallengeId == challengeId && l.RevokedAtUtc == null &&
                    l.ExpiresAtUtc > now)
        .OrderByDescending(l => l.CreatedAtUtc).FirstOrDefaultAsync();
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetLiveLink failed for CircleId={CircleId}", circleId);
      throw;
    }
  }

  public async Task<Result<CircleLinkPrincipal>> CreateLink(Guid circleId, string code, CircleLinkRecord record,
    DateTime expiresAtUtc)
  {
    try
    {
      var data = record.ToData(circleId, code, DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc));
      db.CircleLinks.Add(data);
      await db.SaveChangesAsync();
      db.ChangeTracker.Clear();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "CreateLink failed for CircleId={CircleId}", circleId);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  public async Task<Result<int>> RevokeLinks(Guid circleId, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      return await db.CircleLinks.Where(l => l.CircleId == circleId && l.RevokedAtUtc == null)
        .ExecuteUpdateAsync(s => s.SetProperty(l => l.RevokedAtUtc, now));
    }
    catch (Exception e)
    {
      logger.LogError(e, "RevokeLinks failed for CircleId={CircleId}", circleId);
      throw;
    }
  }

  public async Task<Result<CircleLinkPrincipal?>> GetLink(string code)
  {
    try
    {
      return (await db.CircleLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Code == code))?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "GetLink failed");
      throw;
    }
  }

  public async Task<Result<JoinOutcome>> Join(JoinCommand command)
  {
    await using var tx = await db.Database.BeginTransactionAsync();
    try
    {
      var now = DateTime.SpecifyKind(command.NowUtc, DateTimeKind.Utc);
      // The user's lock first (slots, habits), then the circle's (its 10 places), always in that order.
      await db.Database.LockUser(command.UserId);
      await db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({"circle:" + command.CircleId}, 0))");

      if (!await db.Circles.AnyAsync(c => c.Id == command.CircleId && c.ArchivedAtUtc == null))
        return await Fail(tx, new ChallengeException(ChallengeError.InviteCancelled));

      var member = await db.CircleMembers.AnyAsync(m => m.CircleId == command.CircleId && m.UserId == command.UserId);
      if (!member)
      {
        if (command.RequireMember)
          return await Fail(tx, new NotFoundException("Circle not found", typeof(CirclePrincipal),
            command.CircleId.ToString()));
        var count = await db.CircleMembers.CountAsync(m => m.CircleId == command.CircleId);
        if (count >= CircleRules.MaxMembers) return await Fail(tx, new ChallengeException(ChallengeError.CircleFull));
      }

      Guid? habitId = null;
      if (command.ChallengeId is { } challengeId && command.Habit is { } choice)
      {
        var challenge = await db.Challenges.FirstOrDefaultAsync(c => c.Id == challengeId && c.CircleId == command.CircleId);
        if (challenge == null)
          return await Fail(tx, new NotFoundException("Challenge not found", typeof(ChallengePrincipal),
            challengeId.ToString()));
        var p = await db.ChallengeParticipants.FirstOrDefaultAsync(x =>
          x.ChallengeId == challengeId && x.UserId == command.UserId);

        if (p is { Status: (int)ParticipantStatus.Joined, HabitId: { } existing })
          habitId = existing; // a retry: same result, no second habit
        else
        {
          if (challenge.Status != (int)ChallengeStatus.Upcoming || now >= challenge.JoinDeadlineUtc)
            return await Fail(tx, new ChallengeException(ChallengeError.JoinClosed));
          // Through a link anyone may join; otherwise the person must have been asked.
          if (p == null && command.InviteId == null && command.RequireMember)
            return await Fail(tx, new NotFoundException("Challenge invite not found", typeof(ChallengePrincipal),
              challengeId.ToString()));
          if (p is { Status: (int)ParticipantStatus.Left or (int)ParticipantStatus.Removed })
            return await Fail(tx, new ChallengeException(ChallengeError.JoinClosed));
          if (await ChallengeRepository.CountSlots(db, command.UserId) >= command.Slots!.Limit)
            return await Fail(tx, new ChallengeException(ChallengeError.SlotsFull));

          var habit = await ChallengeRepository.AddHabit(db, command.UserId, challenge, choice);
          if (habit.IsFailure()) return await Fail(tx, habit.FailureOrDefault());
          habitId = habit.Get();
          if (p == null)
          {
            p = new ChallengeParticipantData { ChallengeId = challengeId, UserId = command.UserId, InvitedAtUtc = now };
            db.ChallengeParticipants.Add(p);
          }

          p.Status = (int)ParticipantStatus.Joined;
          p.HabitId = habitId;
          p.Timezone = choice.Timezone;
          p.JoinedAtUtc = now;
          p.SlotReleasedAtUtc = null;
        }
      }

      if (!member)
        db.CircleMembers.Add(new CircleMemberData { CircleId = command.CircleId, UserId = command.UserId, JoinedAtUtc = now });
      await db.SaveChangesAsync();
      if (command.InviteId is { } inviteId)
        await db.CircleInvites.Where(i => i.Id == inviteId && i.Status == (int)CircleInviteStatus.Pending)
          .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, (int)CircleInviteStatus.Accepted)
            .SetProperty(i => i.ResolvedAtUtc, now));
      await tx.CommitAsync();
      db.ChangeTracker.Clear();
      return new JoinOutcome(command.CircleId, habitId == null ? null : command.ChallengeId, habitId);
    }
    catch (Exception e) when (UserLock.IsLockTimeout(e))
    {
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
      return new UserBusyException(command.UserId);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Join failed for UserId={UserId} CircleId={CircleId}", command.UserId, command.CircleId);
      await tx.RollbackAsync();
      db.ChangeTracker.Clear();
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

  private async Task<Result<JoinOutcome>> Fail(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
    Exception e)
  {
    await tx.RollbackAsync();
    db.ChangeTracker.Clear();
    return e;
  }
}
