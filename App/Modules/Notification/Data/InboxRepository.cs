using App.StartUp.Database;
using CSharp_Result;
using Domain.Notification;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Notification.Data;

public class InboxRepository(MainDbContext db, ILogger<InboxRepository> logger) : IInboxRepository
{
  public async Task<Result<InboxNotificationPrincipal>> Create(string userId, InboxNotificationRecord record)
  {
    var data = record.ToData(userId);
    // Postgres keeps microseconds: truncate so what Create returns equals what Search later reads.
    data.CreatedAtUtc = new DateTime(data.CreatedAtUtc.Ticks - data.CreatedAtUtc.Ticks % 10, DateTimeKind.Utc);
    data.UpdatedAtUtc = data.CreatedAtUtc;
    try
    {
      db.InboxNotifications.Add(data);
      await db.SaveChangesAsync();
      if (data.FriendRequestId == null) return data.ToPrincipal() with { Created = true };
      // Read the current outcome even when this context previously loaded the Pending row.
      return (await db.InboxNotifications.AsNoTracking().Include(x => x.FriendRequest)
        .SingleAsync(x => x.Id == data.Id)).ToPrincipal() with { Created = true };
    }
    catch (UniqueConstraintException) when (record.DedupeKey != null)
    {
      // Already posted to this user (an outbox retry, or a racing post): hand back that one.
      db.Entry(data).State = EntityState.Detached;
      try
      {
        var existing = await db.InboxNotifications.AsNoTracking().Include(x => x.FriendRequest)
          .Where(x => x.UserId == userId && x.DedupeKey == record.DedupeKey)
          .FirstAsync();
        logger.LogInformation("Inbox notification deduped for UserId={UserId} DedupeKey={DedupeKey} Id={Id}",
          userId, record.DedupeKey, existing.Id);
        return existing.ToPrincipal();
      }
      catch (Exception e)
      {
        logger.LogError(e, "Reading deduped inbox notification failed for UserId={UserId} DedupeKey={DedupeKey}",
          userId, record.DedupeKey);
        throw;
      }
    }
    catch (Exception e)
    {
      db.Entry(data).State = EntityState.Detached;
      logger.LogError(e, "Create inbox notification failed for UserId={UserId} Kind={Kind}", userId, record.Kind);
      throw;
    }
  }

  public async Task<Result<InboxNotificationPrincipal>> Upsert(string userId, InboxNotificationRecord record, bool bump,
    DateTime atUtc)
  {
    try
    {
      var at = new DateTime(atUtc.Ticks - atUtc.Ticks % 10, DateTimeKind.Utc);
      // One statement, so two teammates finishing at once both land on the same row.
      var rows = await db.InboxNotifications.FromSql($@"
        INSERT INTO ""InboxNotifications""
          (""Id"", ""UserId"", ""Kind"", ""Title"", ""Body"", ""ActorUserId"", ""Data"", ""DedupeKey"",
           ""CreatedAtUtc"", ""UpdatedAtUtc"")
        VALUES (gen_random_uuid(), {userId}, {record.Kind}, {record.Title}, {record.Body}, {record.ActorUserId},
                {record.Data}, {record.DedupeKey}, {at}, {at})
        ON CONFLICT (""UserId"", ""DedupeKey"") WHERE ""DedupeKey"" IS NOT NULL DO UPDATE SET
          ""Kind"" = EXCLUDED.""Kind"", ""Title"" = EXCLUDED.""Title"", ""Body"" = EXCLUDED.""Body"",
          ""ActorUserId"" = EXCLUDED.""ActorUserId"", ""Data"" = EXCLUDED.""Data"",
          ""UpdatedAtUtc"" = CASE WHEN {bump} THEN EXCLUDED.""UpdatedAtUtc"" ELSE ""InboxNotifications"".""UpdatedAtUtc"" END,
          ""ReadAtUtc"" = CASE WHEN {bump} THEN NULL ELSE ""InboxNotifications"".""ReadAtUtc"" END
        RETURNING *").AsNoTracking().ToListAsync();
      // An insert keeps this call's time; an update keeps the row's first one.
      var row = rows.Single().ToPrincipal();
      return row with { Created = row.CreatedAtUtc == at };
    }
    catch (Exception e)
    {
      logger.LogError(e, "Upsert inbox notification failed for UserId={UserId} DedupeKey={DedupeKey}", userId,
        record.DedupeKey);
      throw;
    }
  }

  public async Task<Result<bool>> Rewrite(string userId, InboxNotificationRecord record)
  {
    try
    {
      var affected = await db.InboxNotifications
        .Where(x => x.UserId == userId && x.DedupeKey == record.DedupeKey)
        .ExecuteUpdateAsync(s => s
          .SetProperty(x => x.Kind, record.Kind)
          .SetProperty(x => x.Title, record.Title)
          .SetProperty(x => x.Body, record.Body)
          .SetProperty(x => x.Data, record.Data));
      return affected > 0;
    }
    catch (Exception e)
    {
      logger.LogError(e, "Rewrite inbox notification failed for UserId={UserId} DedupeKey={DedupeKey}", userId,
        record.DedupeKey);
      throw;
    }
  }

  public async Task<Result<List<InboxNotificationPrincipal>>> Search(InboxSearch search)
  {
    try
    {
      var query = db.InboxNotifications.AsNoTracking().Where(x => x.UserId == search.UserId);
      if (search.UnreadOnly) query = query.Where(x => x.ReadAtUtc == null);
      // Id breaks ties so pages never overlap or skip rows created at the same instant.
      var data = await query
        .OrderByDescending(x => x.UpdatedAtUtc)
        .ThenByDescending(x => x.Id)
        .Skip(search.Skip)
        .Take(search.Limit)
        .Include(x => x.FriendRequest)
        .ToListAsync();
      return data.Select(x => x.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Search inbox failed for UserId={UserId}", search.UserId);
      throw;
    }
  }

  public async Task<Result<int>> UnreadCount(string userId)
  {
    try
    {
      return await db.InboxNotifications.AsNoTracking()
        .Where(x => x.UserId == userId && x.ReadAtUtc == null)
        .CountAsync();
    }
    catch (Exception e)
    {
      logger.LogError(e, "UnreadCount inbox failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<Unit?>> MarkRead(string userId, Guid id, DateTime atUtc)
  {
    try
    {
      var at = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
      // Already-read notifications still match (so the call is idempotent) but keep their first read time.
      var affected = await db.InboxNotifications
        .Where(x => x.Id == id && x.UserId == userId)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAtUtc, x => x.ReadAtUtc ?? at));
      if (affected == 0) return (Unit?)null;
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "MarkRead inbox failed for UserId={UserId} Id={Id}", userId, id);
      throw;
    }
  }

  public async Task<Result<int>> MarkAllRead(string userId, DateTime atUtc)
  {
    try
    {
      var at = DateTime.SpecifyKind(atUtc, DateTimeKind.Utc);
      return await db.InboxNotifications
        .Where(x => x.UserId == userId && x.ReadAtUtc == null)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAtUtc, at));
    }
    catch (Exception e)
    {
      logger.LogError(e, "MarkAllRead inbox failed for UserId={UserId}", userId);
      throw;
    }
  }
}
