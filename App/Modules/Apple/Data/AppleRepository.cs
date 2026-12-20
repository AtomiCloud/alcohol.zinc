using App.Modules.System;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Apple;
using EntityFramework.Exceptions.Common;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Apple.Data;

// Never logs tokens or codes.
public class AppleTokenRepository(
  MainDbContext db,
  IEncryptor encryptor,
  ILogger<AppleTokenRepository> logger
) : IAppleTokenRepository
{
  public async Task<Result<AppleTokenPrincipal?>> Get(string userId)
  {
    try
    {
      var data = await db.AppleTokens.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId);
      return data?.ToPrincipal(encryptor);
    }
    catch (Exception e)
    {
      logger.LogError(e, "Get Apple token failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<AppleTokenPrincipal>> Upsert(string userId, AppleTokenRecord record)
  {
    try
    {
      try
      {
        return await Save(userId, record);
      }
      catch (UniqueConstraintException)
      {
        // Another sign-in of the same user inserted first: update that row instead.
        db.ChangeTracker.Clear();
        return await Save(userId, record);
      }
    }
    catch (Exception e)
    {
      logger.LogError(e, "Upsert Apple token failed for UserId={UserId}", userId);
      db.ChangeTracker.Clear();
      throw;
    }
  }

  private async Task<AppleTokenPrincipal> Save(string userId, AppleTokenRecord record)
  {
    var data = await db.AppleTokens.FirstOrDefaultAsync(x => x.UserId == userId);
    if (data == null) db.AppleTokens.Add(data = record.ToData(userId, encryptor));
    else data.ToData(record, encryptor);
    await db.SaveChangesAsync();
    return data.ToPrincipal(encryptor);
  }

  public async Task<Result<Unit?>> Delete(string userId)
  {
    try
    {
      var count = await db.AppleTokens.Where(x => x.UserId == userId).ExecuteDeleteAsync();
      return count == 0 ? (Unit?)null : new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Delete Apple token failed for UserId={UserId}", userId);
      throw;
    }
  }
}

public class AppleRevocationRepository(
  MainDbContext db,
  IEncryptor encryptor,
  ILogger<AppleRevocationRepository> logger
) : IAppleRevocationRepository
{
  public async Task<Result<Unit>> Enqueue(AppleRevocationRecord record)
  {
    try
    {
      db.AppleRevocations.Add(record.ToData(encryptor));
      await db.SaveChangesAsync();
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Enqueue Apple revocation failed");
      throw;
    }
  }

  public async Task<Result<List<AppleRevocationPrincipal>>> Claim(int batchSize, TimeSpan lease)
  {
    try
    {
      // Claim and return in one statement; SKIP LOCKED hands each row to one worker across pods.
      var now = DateTime.UtcNow;
      var claimed = await db.AppleRevocations
        .FromSqlRaw(@"
          UPDATE ""AppleRevocations"" SET ""Attempts"" = ""Attempts"" + 1, ""NextAttemptAtUtc"" = {0}
          WHERE ""Id"" IN (
            SELECT ""Id"" FROM ""AppleRevocations""
            WHERE ""NextAttemptAtUtc"" <= {1}
            ORDER BY ""NextAttemptAtUtc""
            LIMIT {2}
            FOR UPDATE SKIP LOCKED
          )
          RETURNING *",
          now + lease, now, batchSize)
        .AsNoTracking()
        .ToListAsync();
      return claimed.Select(x => x.ToPrincipal(encryptor)).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Claim Apple revocations failed");
      throw;
    }
  }

  public async Task<Result<Unit>> Reschedule(Guid id, DateTime nextAttemptAtUtc)
  {
    try
    {
      var next = DateTime.SpecifyKind(nextAttemptAtUtc, DateTimeKind.Utc);
      await db.AppleRevocations.Where(x => x.Id == id)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptAtUtc, next));
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Reschedule Apple revocation failed for Id={Id}", id);
      throw;
    }
  }

  public async Task<Result<Unit>> Delete(Guid id)
  {
    try
    {
      await db.AppleRevocations.Where(x => x.Id == id).ExecuteDeleteAsync();
      return new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Delete Apple revocation failed for Id={Id}", id);
      throw;
    }
  }
}
