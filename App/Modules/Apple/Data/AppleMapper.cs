using App.Modules.System;
using Domain.Apple;

namespace App.Modules.Apple.Data;

public static class AppleMapper
{
  public static AppleTokenData ToData(this AppleTokenRecord record, string userId, IEncryptor encryptor) =>
    new AppleTokenData { UserId = userId, RefreshToken = "", CodeHash = "" }.ToData(record, encryptor);

  public static AppleTokenData ToData(this AppleTokenData data, AppleTokenRecord record, IEncryptor encryptor)
  {
    data.RefreshToken = encryptor.Encrypt(record.RefreshToken);
    data.CodeHash = record.CodeHash;
    data.UpdatedAt = DateTime.UtcNow;
    return data;
  }

  public static AppleTokenRecord ToRecord(this AppleTokenData data, IEncryptor encryptor) => new()
  {
    RefreshToken = encryptor.Decrypt(data.RefreshToken),
    CodeHash = data.CodeHash
  };

  public static AppleTokenPrincipal ToPrincipal(this AppleTokenData data, IEncryptor encryptor) => new()
  {
    Id = data.Id,
    UserId = data.UserId,
    Record = data.ToRecord(encryptor)
  };

  // Enqueued a minute out: the request that queued it just failed.
  public static AppleRevocationData ToData(this AppleRevocationRecord record, IEncryptor encryptor) => new()
  {
    RefreshToken = encryptor.Encrypt(record.RefreshToken),
    NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(1)
  };

  public static AppleRevocationRecord ToRecord(this AppleRevocationData data, IEncryptor encryptor) => new()
  {
    RefreshToken = encryptor.Decrypt(data.RefreshToken)
  };

  public static AppleRevocationPrincipal ToPrincipal(this AppleRevocationData data, IEncryptor encryptor) => new()
  {
    Id = data.Id,
    Attempts = data.Attempts,
    Record = data.ToRecord(encryptor)
  };
}
