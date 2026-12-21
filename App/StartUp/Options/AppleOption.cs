using System.ComponentModel.DataAnnotations;

namespace App.StartUp.Options;

// Sign in with Apple: Zinc keeps each user's Apple refresh token and revokes it when the account is
// deleted. Off (Enabled false, or any value below empty): PUT User/Me/Apple returns 503 and account
// deletion skips the revoke (the token waits in the retry queue). TeamId, KeyId and PrivateKey come
// from the environment (Atomi_Apple__TeamId, Atomi_Apple__KeyId, Atomi_Apple__PrivateKey).
public class AppleOption
{
  public const string Key = "Apple";

  public bool Enabled { get; set; } = false;

  // Apple Developer team ID (10 characters).
  public string TeamId { get; set; } = string.Empty;

  // Key ID of the Sign in with Apple key (.p8).
  public string KeyId { get; set; } = string.Empty;

  // The iOS app's bundle ID of this landscape (the audience of its Apple codes).
  public string ClientId { get; set; } = string.Empty;

  // The .p8 file's text (PEM). Line breaks may be written as \n.
  public string PrivateKey { get; set; } = string.Empty;

  // Revoke attempts of a queued token before it is dropped (backoff 2, 4, 8 ... minutes, at most a day).
  [Range(1, 100)] public int MaxAttempts { get; set; } = 20;

  public bool Configured => Enabled
                            && !string.IsNullOrWhiteSpace(TeamId)
                            && !string.IsNullOrWhiteSpace(KeyId)
                            && !string.IsNullOrWhiteSpace(ClientId)
                            && !string.IsNullOrWhiteSpace(PrivateKey);
}
