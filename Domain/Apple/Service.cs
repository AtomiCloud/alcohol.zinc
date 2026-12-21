using System.Security.Cryptography;
using System.Text;
using CSharp_Result;
using Microsoft.Extensions.Logging;

namespace Domain.Apple;

public interface IAppleService
{
  // Swaps the code from the app's Apple sign-in for a refresh token and keeps it (encrypted).
  // The same code again is a no-op; a new code replaces the stored token.
  Task<Result<Unit>> Link(string userId, string authorizationCode);

  Task<Result<bool>> HasToken(string userId);

  // Revokes the user's Apple token for account deletion. Without a stored token, a fresh code from
  // the app (if any) is swapped first. When Apple fails, is down or is not configured, the token
  // goes to the retry queue. Never fails because of Apple, so it never blocks the deletion.
  Task<Result<Unit>> RevokeForDeletion(string userId, string? authorizationCode);

  // One queued token: revoke it, or try again later with backoff. Dropped after maxAttempts.
  Task<Result<Unit>> RetryRevocation(AppleRevocationPrincipal item, int maxAttempts, DateTime? nowUtc = null);
}

public class AppleService(
  IAppleApi api,
  IAppleTokenRepository tokens,
  IAppleRevocationRepository revocations,
  ILogger<AppleService> logger
) : IAppleService
{
  private static readonly TimeSpan MaxBackoff = TimeSpan.FromDays(1);

  public async Task<Result<Unit>> Link(string userId, string authorizationCode)
  {
    if (!api.Enabled) return new AppleUnavailableException(AppleUnavailableReason.NotConfigured);

    var codeHash = Hash(authorizationCode);
    var stored = await tokens.Get(userId);
    if (stored.IsFailure()) return stored.FailureOrDefault();
    if (stored.Get()?.Record.CodeHash == codeHash) return new Unit();

    var exchanged = await api.ExchangeCode(authorizationCode);
    if (exchanged.IsFailure()) return new AppleUnavailableException(AppleUnavailableReason.AppleError);
    if (exchanged.Get() is not { } refreshToken) return new AppleCodeRejectedException();

    var saved = await tokens.Upsert(userId, new AppleTokenRecord { RefreshToken = refreshToken, CodeHash = codeHash });
    if (saved.IsFailure()) return saved.FailureOrDefault();
    logger.LogInformation("Apple token saved for UserId={UserId}", userId);
    return new Unit();
  }

  public Task<Result<bool>> HasToken(string userId) =>
    tokens.Get(userId).Then(x => x != null, Errors.MapAll);

  public async Task<Result<Unit>> RevokeForDeletion(string userId, string? authorizationCode)
  {
    var stored = await tokens.Get(userId);
    if (stored.IsFailure()) return stored.FailureOrDefault();

    var refreshToken = stored.Get()?.Record.RefreshToken;
    if (refreshToken == null && !string.IsNullOrWhiteSpace(authorizationCode) && api.Enabled)
    {
      var exchanged = await api.ExchangeCode(authorizationCode);
      if (exchanged.IsSuccess()) refreshToken = exchanged.Get();
      if (refreshToken == null)
        logger.LogWarning("Apple code at deletion could not be swapped for UserId={UserId}", userId);
    }

    if (refreshToken == null) return new Unit();

    var revoked = api.Enabled
      ? await api.Revoke(refreshToken)
      : new AppleUnavailableException(AppleUnavailableReason.NotConfigured);
    if (revoked.IsSuccess())
      logger.LogInformation("Apple token revoked for deleted UserId={UserId}", userId);
    else
    {
      logger.LogWarning(revoked.FailureOrDefault(), "Apple revoke failed for UserId={UserId}; queued for retry", userId);
      var queued = await revocations.Enqueue(new AppleRevocationRecord { RefreshToken = refreshToken });
      if (queued.IsFailure()) return queued.FailureOrDefault();
    }

    // Queue first, then delete, so the token is never lost in between.
    if (stored.Get() == null) return new Unit();
    return await tokens.Delete(userId).Then(_ => new Unit(), Errors.MapAll);
  }

  public async Task<Result<Unit>> RetryRevocation(AppleRevocationPrincipal item, int maxAttempts,
    DateTime? nowUtc = null)
  {
    var revoked = await api.Revoke(item.Record.RefreshToken);
    if (revoked.IsSuccess())
    {
      logger.LogInformation("Queued Apple token {Id} revoked after {Attempts} attempts", item.Id, item.Attempts);
      return await revocations.Delete(item.Id);
    }

    if (item.Attempts >= maxAttempts)
    {
      logger.LogError(revoked.FailureOrDefault(), "Dropping queued Apple token {Id} after {Attempts} attempts",
        item.Id, item.Attempts);
      return await revocations.Delete(item.Id);
    }

    var next = (nowUtc ?? DateTime.UtcNow) + Backoff(item.Attempts);
    logger.LogWarning(revoked.FailureOrDefault(), "Queued Apple token {Id} failed (attempt {Attempts}); retry at {Next}",
      item.Id, item.Attempts, next);
    return await revocations.Reschedule(item.Id, next);
  }

  // 2, 4, 8 ... minutes, at most a day.
  public static TimeSpan Backoff(int attempts) =>
    TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Clamp(attempts, 1, 20)), MaxBackoff.TotalMinutes));

  private static string Hash(string code) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}
