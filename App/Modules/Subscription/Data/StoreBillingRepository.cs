using App.StartUp.Database;
using CSharp_Result;
using Domain.Subscription;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Subscription.Data;

public class SubscriptionCheckoutRepository(MainDbContext db, ILogger<SubscriptionCheckoutRepository> logger)
  : ISubscriptionCheckoutRepository
{
  private static readonly int[] Open = [(int)CheckoutStatus.Started, (int)CheckoutStatus.Pending];

  public async Task<Result<SubscriptionCheckoutPrincipal>> Create(string userId, SubscriptionCheckoutRecord record)
  {
    try
    {
      var data = record.ToData(userId);
      db.SubscriptionCheckouts.Add(data);
      await db.SaveChangesAsync();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Create checkout attempt failed for {UserId}", userId);
      throw;
    }
  }

  public async Task<Result<SubscriptionCheckoutPrincipal?>> Get(Guid id)
  {
    try
    {
      var data = await db.SubscriptionCheckouts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get checkout attempt {Id} failed", id);
      throw;
    }
  }

  public async Task<Result<SubscriptionCheckoutPrincipal>> Update(Guid id, SubscriptionCheckoutRecord record)
  {
    try
    {
      var data = await db.SubscriptionCheckouts.FirstAsync(x => x.Id == id);
      data.ToData(record);
      await db.SaveChangesAsync();
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Update checkout attempt {Id} failed", id);
      throw;
    }
  }

  public async Task<Result<SubscriptionCheckoutPrincipal?>> GetOpen(string userId)
  {
    try
    {
      var data = await db.SubscriptionCheckouts.AsNoTracking()
        .Where(x => x.UserId == userId && Open.Contains(x.Status))
        .OrderByDescending(x => x.CreatedAt)
        .FirstOrDefaultAsync();
      return data?.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get open checkout attempt failed for {UserId}", userId);
      throw;
    }
  }

  public async Task<Result<Unit>> CompleteOpen(string userId)
  {
    try
    {
      var now = DateTime.UtcNow;
      await db.SubscriptionCheckouts
        .Where(x => x.UserId == userId && Open.Contains(x.Status))
        .ExecuteUpdateAsync(s => s
          .SetProperty(x => x.Status, (int)CheckoutStatus.Completed)
          .SetProperty(x => x.UpdatedAt, now));
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Complete checkout attempts failed for {UserId}", userId);
      throw;
    }
  }
}

public class SubscriptionConflictRepository(MainDbContext db, ILogger<SubscriptionConflictRepository> logger)
  : ISubscriptionConflictRepository
{
  public async Task<Result<bool>> Create(string userId, SubscriptionConflictRecord record)
  {
    var data = record.ToData(userId);
    try
    {
      db.SubscriptionConflicts.Add(data);
      await db.SaveChangesAsync();
      db.Entry(data).State = EntityState.Detached;
      return true;
    }
    catch (UniqueConstraintException)
    {
      // The same payment was reported again: it is already flagged.
      db.Entry(data).State = EntityState.Detached;
      return false;
    }
    catch (Exception e)
    {
      db.Entry(data).State = EntityState.Detached;
      logger.LogError(e, "Create subscription conflict failed for {UserId}", userId);
      throw;
    }
  }

  public async Task<Result<bool>> HasOpen(string userId)
  {
    try
    {
      return await db.SubscriptionConflicts.AnyAsync(x => x.UserId == userId && !x.Resolved);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Read subscription conflicts failed for {UserId}", userId);
      throw;
    }
  }
}

public class StoreEventRepository(MainDbContext db, ILogger<StoreEventRepository> logger) : IStoreEventRepository
{
  public async Task<Result<bool>> Begin(string eventId, string type, string appUserId)
  {
    var data = new StoreEventData { Id = eventId, Type = type, AppUserId = appUserId };
    try
    {
      db.StoreEvents.Add(data);
      await db.SaveChangesAsync();
      db.Entry(data).State = EntityState.Detached;
      return true;
    }
    catch (UniqueConstraintException)
    {
      // A retry of an event we saw: process it again only if the earlier delivery failed.
      db.Entry(data).State = EntityState.Detached;
      return await db.StoreEvents.AnyAsync(x => x.Id == eventId && x.ProcessedAt == null);
    }
    catch (Exception e)
    {
      db.Entry(data).State = EntityState.Detached;
      logger.LogError(e, "Record store event {EventId} failed", eventId);
      throw;
    }
  }

  public async Task<Result<Unit>> Done(string eventId)
  {
    try
    {
      var now = DateTime.UtcNow;
      await db.StoreEvents.Where(x => x.Id == eventId)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProcessedAt, now));
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Mark store event {EventId} processed failed", eventId);
      throw;
    }
  }
}
