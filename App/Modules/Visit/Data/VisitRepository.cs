using App.StartUp.Database;
using CSharp_Result;
using Domain.Visit;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Visit.Data;

public class VisitRepository(MainDbContext db, ILogger<VisitRepository> logger) : IVisitRepository
{
  public async Task<Result<VisitPrincipal>> Create(string userId, VisitRecord record)
  {
    try
    {
      var existing = await db.Visits.AsNoTracking()
        .FirstOrDefaultAsync(x => x.UserId == userId && x.Date == record.Date);
      if (existing != null) return existing.ToPrincipal();

      var data = new VisitData { UserId = userId, Date = record.Date };
      db.Visits.Add(data);
      await db.SaveChangesAsync();
      return data.ToPrincipal();
    }
    catch (UniqueConstraintException)
    {
      // Two opens on the same date raced: the other insert won, which is the same visit.
      db.ChangeTracker.Clear();
      var winner = await db.Visits.AsNoTracking()
        .FirstAsync(x => x.UserId == userId && x.Date == record.Date);
      return winner.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Create visit failed for UserId={UserId} Date={Date}", userId, record.Date);
      throw;
    }
  }

  public async Task<Result<List<DateOnly>>> ListDates(string userId)
  {
    try
    {
      return await db.Visits.AsNoTracking()
        .Where(x => x.UserId == userId)
        .OrderBy(x => x.Date)
        .Select(x => x.Date)
        .ToListAsync();
    }
    catch (Exception e)
    {
      logger.LogError(e, "ListDates failed for UserId={UserId}", userId);
      throw;
    }
  }
}
