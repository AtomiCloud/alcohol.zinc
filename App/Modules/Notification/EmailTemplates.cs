namespace App.Modules.Notification;

/// <summary>
/// Template ids (embedded resource names under App.Templates.Email.templates)
/// paired with their subjects. Subjects live here — the TSX subject/preview
/// strings are not consumed server-side.
/// </summary>
public static class EmailTemplates
{
  public const string PenaltyCharged = "penalty-charged";
  public const string PenaltyChargedSubject = "Your LazyTax stake receipt";

  public const string PenaltyPaymentFailed = "penalty-payment-failed";
  public const string PenaltyPaymentFailedSubject = "Your LazyTax stake payment didn't go through";

  public const string SubscriptionReceipt = "subscription-receipt";
  public const string SubscriptionReceiptSubject = "Your LazyTax plan receipt";

  public const string SubscriptionPaymentFailed = "subscription-payment-failed";
  public const string SubscriptionPaymentFailedSubject = "Your LazyTax plan payment didn't go through";

  public const string SubscriptionCancelled = "subscription-cancelled";
  public const string SubscriptionCancelledSubject = "Your LazyTax plan change";

  public const string Welcome = "welcome";
  public const string WelcomeSubject = "Welcome to LazyTax. Start with one tiny habit.";

  public const string PaymentConsentChanged = "payment-consent-changed";
  public const string PaymentConsentChangedSubject = "Your LazyTax payment method changed";
}
