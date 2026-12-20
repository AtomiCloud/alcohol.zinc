using CSharp_Result;

namespace Domain.Apple;

public interface IAppleTokenRepository
{
  Task<Result<AppleTokenPrincipal?>> Get(string userId);

  // Saves the user's token, replacing the one stored before (one per user).
  Task<Result<AppleTokenPrincipal>> Upsert(string userId, AppleTokenRecord record);

  // Null when the user has no token.
  Task<Result<Unit?>> Delete(string userId);
}

// Tokens of deleted accounts waiting for Apple to revoke them.
public interface IAppleRevocationRepository
{
  Task<Result<Unit>> Enqueue(AppleRevocationRecord record);

  // Takes up to batchSize due rows, counts the attempt and hides each row for lease, so one pod
  // works on a row at a time.
  Task<Result<List<AppleRevocationPrincipal>>> Claim(int batchSize, TimeSpan lease);

  // Tries the row again at nextAttemptAtUtc.
  Task<Result<Unit>> Reschedule(Guid id, DateTime nextAttemptAtUtc);

  Task<Result<Unit>> Delete(Guid id);
}

// Apple's Sign in with Apple REST API (appleid.apple.com/auth).
public interface IAppleApi
{
  // False when the Apple config is missing or turned off: nothing may call Apple.
  bool Enabled { get; }

  // The refresh token for the code. Null when Apple rejects the code (invalid_grant).
  Task<Result<string?>> ExchangeCode(string authorizationCode);

  Task<Result<Unit>> Revoke(string refreshToken);
}
