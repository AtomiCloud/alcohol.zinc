using App.StartUp.Database;
using CSharp_Result;
using Domain.Subscription;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Subscription.Data;

public class SubscriptionEventRepository(MainDbContext db, ILogger<SubscriptionEventRepository> logger)
  : ISubscriptionEventRepository
{
  public async Task<Result<SubscriptionEventPrincipal>> Create(string userId, SubscriptionEventRecord record)
  {
    var data = record.ToData(userId);
    // Postgres keeps microseconds: truncate so what Create returns equals what Search later reads.
    data.OccurredAtUtc = new DateTime(data.OccurredAtUtc.Ticks - data.OccurredAtUtc.Ticks % 10, DateTimeKind.Utc);
    try
    {
      db.SubscriptionEvents.Add(data);
      await db.SaveChangesAsync();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      db.Entry(data).State = EntityState.Detached;
      logger.LogError(e, "Create subscription event failed for UserId={UserId} Type={Type}", userId, record.Type);
      throw;
    }
  }

  public async Task<Result<List<SubscriptionEventPrincipal>>> Search(SubscriptionEventSearch search)
  {
    try
    {
      // Id breaks ties so pages never overlap or skip rows of the same instant.
      var data = await db.SubscriptionEvents.AsNoTracking()
        .Where(x => x.UserId == search.UserId)
        .OrderByDescending(x => x.OccurredAtUtc)
        .ThenByDescending(x => x.Id)
        .Skip(search.Skip)
        .Take(search.Limit)
        .ToListAsync();
      return data.Select(x => x.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Search subscription events failed for {@Search}", search);
      throw;
    }
  }
}
