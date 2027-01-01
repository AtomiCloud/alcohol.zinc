using CSharp_Result;
using Domain.Exceptions;
using Microsoft.Extensions.Logging;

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

// A phone notification. Data reaches the app on tap (string values only). A phone that stays off
// longer than Ttl never gets it. Silent: shown without sound. ThreadId groups notifications (one
// group per quest); CollapseKey replaces an earlier one with the same key. Category: the iPhone's
// notification actions (e.g. QUEST_OPEN: Check in, Later). DataOnly: nothing is shown or heard; the
// app wakes in the background with Data (e.g. to redraw its home screen widget). Title and Body are
// not sent.
public record PushMessage(string Title, string Body, Dictionary<string, string> Data, TimeSpan Ttl)
{
  public bool Silent { get; init; }
  public bool DataOnly { get; init; }
  public string? ThreadId { get; init; }
  public string? CollapseKey { get; init; }
  public string? Category { get; init; }
}

public enum PushOutcome
{
  Sent,
  Dead, // The token is never valid again (app removed, signed out, malformed): drop it.
  Retry, // FCM could not take it now (busy, overloaded, its own error, unreachable): send again later.
}

// What became of a push to one phone. RetryAfter: FCM's Retry-After, when it gave one.
public record PushResult(PushOutcome Outcome, TimeSpan? RetryAfter = null)
{
  public static readonly PushResult Sent = new(PushOutcome.Sent);
  public static readonly PushResult Dead = new(PushOutcome.Dead);
  public static PushResult Retry(TimeSpan? after = null) => new(PushOutcome.Retry, after);
}

// What became of a push to all of a person's phones. Phones: how many got it. Retry: at least one
// could not take it now (FCM's RetryAfter, the longest, when it gave one).
public record PushReport(int Phones, bool Retry, TimeSpan? RetryAfter);

// Delivers to one token (Firebase Cloud Messaging).
public interface IPushSender
{
  // False when pushes are not set up on this landscape: Send must not be called.
  bool Enabled { get; }

  Task<Result<PushResult>> Send(string token, PushMessage message);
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

  // Best effort to each of the user's phones; drops tokens Firebase calls dead. Never fails: says
  // how many phones took it, and whether one could take it later.
  Task<PushReport> Push(string userId, PushMessage message);
}

public class DeviceService(IDeviceRepository repo, IPushSender sender, ILogger<DeviceService> logger) : IDeviceService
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

  public async Task<PushReport> Push(string userId, PushMessage message)
  {
    if (!sender.Enabled) return new PushReport(0, false, null);
    var sent = 0;
    var retry = false;
    TimeSpan? retryAfter = null;
    try
    {
      var devices = await repo.ListForUsers([userId]);
      if (devices.IsFailure())
      {
        logger.LogError(devices.FailureOrDefault(), "Listing devices for push failed for UserId={UserId}", userId);
        return new PushReport(0, false, null);
      }

      foreach (var d in devices.Get())
      {
        var r = await sender.Send(d.Record.Token, message);
        if (r.IsFailure())
        {
          logger.LogWarning(r.FailureOrDefault(), "Push to a {Platform} device of UserId={UserId} failed",
            d.Record.Platform, userId);
          continue;
        }

        var result = r.Get();
        switch (result.Outcome)
        {
          case PushOutcome.Sent:
            sent++;
            break;
          case PushOutcome.Retry:
            logger.LogInformation("FCM could not take a push to a {Platform} device of UserId={UserId} now",
              d.Record.Platform, userId);
            retry = true;
            if (result.RetryAfter is { } after && (retryAfter == null || after > retryAfter)) retryAfter = after;
            break;
          case PushOutcome.Dead:
            logger.LogInformation("Dropping a dead {Platform} push token of UserId={UserId}", d.Record.Platform,
              userId);
            await repo.Delete(userId, d.Record.Token);
            break;
        }
      }
    }
    catch (Exception e)
    {
      logger.LogError(e, "Push to UserId={UserId} threw", userId);
    }

    return new PushReport(sent, retry, retryAfter);
  }
}
