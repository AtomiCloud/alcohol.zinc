namespace Domain.Apple;

// The Apple refresh token of a user who signed in with Apple, kept only to revoke it when the
// account is deleted (App Store guideline 5.1.1(v)). CodeHash is the SHA-256 of the authorization
// code it came from, so sending the same code again is a no-op.
public record AppleTokenRecord
{
  public required string RefreshToken { get; init; }
  public required string CodeHash { get; init; }
}

public record AppleTokenPrincipal
{
  public required Guid Id { get; init; }
  public required string UserId { get; init; }
  public required AppleTokenRecord Record { get; init; }
}

// A refresh token of a deleted account that Apple did not revoke yet.
public record AppleRevocationRecord
{
  public required string RefreshToken { get; init; }
}

public record AppleRevocationPrincipal
{
  public required Guid Id { get; init; }
  public required int Attempts { get; init; }
  public required AppleRevocationRecord Record { get; init; }
}

public enum AppleUnavailableReason
{
  // Apple config (team, key, client ID, private key) is missing or turned off.
  NotConfigured,

  // Apple did not answer, or answered with an error that is not about the code.
  AppleError,
}

public class AppleUnavailableException(AppleUnavailableReason reason)
  : Exception($"Sign in with Apple is unavailable: {reason}")
{
  public AppleUnavailableReason Reason { get; } = reason;
}

// Apple refused the authorization code: expired (5 minutes), already used, or for another app.
public class AppleCodeRejectedException() : Exception("Apple rejected the authorization code");
