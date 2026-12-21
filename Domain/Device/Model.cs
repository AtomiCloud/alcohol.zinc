using CSharp_Result;
using Domain.Exceptions;

namespace Domain.Device;

// A phone's push token (FCM registration token). A token belongs to one user at a time: signing in
// with another account on the same phone moves it.
public record DeviceRecord
{
  public required string Token { get; init; }
  public required string Platform { get; init; } // ios | android
}

public record DevicePrincipal
{
  public required string UserId { get; init; }
  public required DateTime UpdatedAtUtc { get; init; }
  public required DeviceRecord Record { get; init; }
}

public interface IDeviceRepository
{
  Task<Result<DevicePrincipal>> Upsert(string userId, DeviceRecord record, DateTime nowUtc);

  // Null when the token isn't the user's.
  Task<Result<Unit?>> Delete(string userId, string token);

  Task<Result<List<DevicePrincipal>>> ListForUsers(List<string> userIds);
}

public interface IDeviceService
{
  Task<Result<DevicePrincipal>> Register(string userId, DeviceRecord record);
  Task<Result<Unit?>> Unregister(string userId, string token);
}

public class DeviceService(IDeviceRepository repo) : IDeviceService
{
  public const int TokenMaxLength = 512;
  public static readonly string[] Platforms = ["ios", "android"];

  public Task<Result<DevicePrincipal>> Register(string userId, DeviceRecord record)
  {
    var token = (record.Token ?? "").Trim();
    var platform = (record.Platform ?? "").Trim().ToLowerInvariant();
    var errors = new Dictionary<string, string[]>();
    if (token.Length == 0 || token.Length > TokenMaxLength)
      errors["token"] = [$"token must be 1 to {TokenMaxLength} characters"];
    if (!Platforms.Contains(platform)) errors["platform"] = ["platform must be ios or android"];
    if (errors.Count > 0) return Task.FromResult<Result<DevicePrincipal>>(new InvalidRequestException(errors));
    return repo.Upsert(userId, new DeviceRecord { Token = token, Platform = platform }, DateTime.UtcNow);
  }

  public Task<Result<Unit?>> Unregister(string userId, string token) => repo.Delete(userId, (token ?? "").Trim());
}
