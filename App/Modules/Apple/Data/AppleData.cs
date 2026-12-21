using System.ComponentModel.DataAnnotations;

namespace App.Modules.Apple.Data;

// A user's Apple refresh token (encrypted, IEncryptor), kept only to revoke it on account deletion.
// No foreign key to Users: the app may send the code before it creates the user. The account
// deletion deletes the row (AppleService.RevokeForDeletion).
public class AppleTokenData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }

  [MaxLength(2048)]
  public required string RefreshToken { get; set; }

  // SHA-256 (hex) of the authorization code the token came from.
  [MaxLength(64)]
  public required string CodeHash { get; set; }

  public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

// Retry queue: tokens of deleted accounts that Apple did not revoke yet. Deleted once revoked or
// after the last attempt. Holds no user ID.
public class AppleRevocationData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(2048)]
  public required string RefreshToken { get; set; }

  public int Attempts { get; set; }

  // Due time of the next attempt. A claim moves it forward by the lease.
  public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;

  public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
