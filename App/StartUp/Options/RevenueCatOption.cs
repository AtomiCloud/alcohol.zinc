using System.ComponentModel.DataAnnotations;

namespace App.StartUp.Options;

// Store billing (Apple In-App Purchase and Google Play Billing) through RevenueCat. zinc reads each
// user's store plan with the secret API key and accepts RevenueCat's webhook. Secrets come from the
// environment: Atomi_RevenueCat__SecretApiKey and Atomi_RevenueCat__WebhookAuthorization. Off, or a
// secret empty: the webhook answers 404 and store sync 503.
public class RevenueCatOption
{
  public const string Key = "RevenueCat";

  public bool Enabled { get; set; } = false;

  // Secret API key (sk_...) with read access to customers.
  public string SecretApiKey { get; set; } = string.Empty;

  // The Authorization header value set on the RevenueCat webhook. "Bearer <value>" also matches.
  public string WebhookAuthorization { get; set; } = string.Empty;

  // How long a tap on buy blocks a purchase through another source.
  [Range(1, 1440)] public int ReservationMinutes { get; set; } = 30;

  // Apple Ask to Buy sends nothing when a parent declines or ignores the request: stop waiting then.
  [Range(1, 720)] public int ApplePendingHours { get; set; } = 24;

  // Google Play resolves a pending payment itself; this only stops a lost one blocking forever.
  [Range(1, 2160)] public int GooglePendingHours { get; set; } = 168;

  // Count RevenueCat Test Store purchases as store plans. Test landscapes only: the Test Store charges
  // nobody.
  public bool TestStore { get; set; } = false;

  public bool Configured => Enabled && !string.IsNullOrWhiteSpace(SecretApiKey);

  public bool WebhookConfigured => Enabled && !string.IsNullOrWhiteSpace(WebhookAuthorization);
}
