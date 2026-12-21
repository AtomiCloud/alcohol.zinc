using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Device;
using Microsoft.EntityFrameworkCore;

namespace App.Modules.Device.Data;

// One row per push token; deleted with its user's account.
public class DeviceTokenData
{
  [Key, MaxLength(512)]
  public required string Token { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  [MaxLength(16)]
  public required string Platform { get; set; }

  public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public static class DeviceMapper
{
  public static DeviceTokenData ToData(this DeviceRecord record, string userId) =>
    new() { Token = record.Token, UserId = userId, Platform = record.Platform };

  public static DeviceRecord ToRecord(this DeviceTokenData data) => new() { Token = data.Token, Platform = data.Platform };

  public static DevicePrincipal ToPrincipal(this DeviceTokenData data) => new()
  {
    UserId = data.UserId,
    UpdatedAtUtc = DateTime.SpecifyKind(data.UpdatedAtUtc, DateTimeKind.Utc),
    Record = data.ToRecord(),
  };
}

public class DeviceRepository(MainDbContext db, ILogger<DeviceRepository> logger) : IDeviceRepository
{
  public async Task<Result<DevicePrincipal>> Upsert(string userId, DeviceRecord record, DateTime nowUtc)
  {
    try
    {
      var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
      await db.Database.ExecuteSqlAsync($@"
        INSERT INTO ""DeviceTokens"" (""Token"", ""UserId"", ""Platform"", ""UpdatedAtUtc"")
        VALUES ({record.Token}, {userId}, {record.Platform}, {now})
        ON CONFLICT (""Token"") DO UPDATE SET
          ""UserId"" = EXCLUDED.""UserId"", ""Platform"" = EXCLUDED.""Platform"", ""UpdatedAtUtc"" = EXCLUDED.""UpdatedAtUtc""");
      var data = record.ToData(userId);
      data.UpdatedAtUtc = now;
      return data.ToPrincipal();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Upsert device token failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<Unit?>> Delete(string userId, string token)
  {
    try
    {
      var deleted = await db.DeviceTokens.Where(d => d.Token == token && d.UserId == userId).ExecuteDeleteAsync();
      return deleted == 0 ? (Unit?)null : new Unit();
    }
    catch (Exception e)
    {
      logger.LogError(e, "Delete device token failed for UserId={UserId}", userId);
      throw;
    }
  }

  public async Task<Result<List<DevicePrincipal>>> ListForUsers(List<string> userIds)
  {
    try
    {
      var data = await db.DeviceTokens.AsNoTracking().Where(d => userIds.Contains(d.UserId)).ToListAsync();
      return data.Select(d => d.ToPrincipal()).ToList();
    }
    catch (Exception e)
    {
      logger.LogError(e, "List device tokens failed");
      throw;
    }
  }
}
