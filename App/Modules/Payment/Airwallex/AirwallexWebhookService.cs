using App.Error.Common;
using App.Error.V1;
using App.StartUp.Registry;
using App.StartUp.Services.Auth;
using App.Utility;
using CSharp_Result;
using Domain.Notification;
using Domain.Payment;
using Domain.Penalty;

namespace App.Modules.Payment.Airwallex;

public class AirwallexWebhookService(
  IPaymentService paymentService,
  IAuthManagement authManagement,
  AirwallexEventAdapter adapter,
  AirwallexHmacCalculator airwallexHmacCalculator,
  IEmailNotifier notifier,
  IPenaltyRepository penalties,
  ILogger<AirwallexWebhookService> logger
)
{
  public Task<Result<Unit>> ProcessEvent(
    AirwallexEvent evt,
    string timestamp,
    string payload,
    string signature
  )
  {
    return airwallexHmacCalculator
      .Compute(timestamp, payload)
      .ToAsyncResult()
      .Then(x =>
        x == signature
          ? new Unit().ToResult()
          : new Unauthorized(
            "Incorrect Signature",
            [new Scope("x-signature", signature)],
            [new Scope("x-signature", x)]
          ).ToException()
      )
      .ThenAwait(_ => this.RouteEvent(evt));
  }

  private Task<Result<Unit>> RouteEvent(AirwallexEvent evt)
  {
    return evt.Name switch
    {
      "payment_consent.verified" or "payment_consent.verification_failed" => this.ProcessPaymentConsentEvent(evt),
      _ => this.LogUnknownEvent(evt)
    };
  }

  private Task<Result<Unit>> ProcessPaymentConsentEvent(AirwallexEvent evt)
  {
    var (customerId, consentId, status, purpose) = adapter.ProcessPaymentConsentEvent(evt);
    logger.LogInformation(
      "Processing payment consent event: {EventName}, CustomerId: {CustomerId}, ConsentId: {ConsentId}, Status: {Status}, Purpose: {Purpose}",
      evt.Name, customerId, consentId, status, purpose);

    // Classification depends on the client setting merchant_trigger_reason at
    // consent creation (docs/payment-consents.md). An empty reason classifies
    // as Penalty by design (legacy consents), but a NEW consent arriving
    // without one is a frontend contract violation worth surfacing loudly —
    // a mislabelled subscription consent would overwrite the penalty columns.
    if (string.IsNullOrEmpty(evt.Data.Object.MerchantTriggerReason))
      logger.LogWarning(
        "Consent {ConsentId} for {CustomerId} carries no merchant_trigger_reason; classified as Penalty — verify the client sets it",
        consentId, customerId);

    return paymentService
      .UpdatePaymentConsentAsync(customerId, consentId, status, purpose)
      .ThenAwait(async Task<Result<Unit>> (update) =>
      {
        var customer = update?.Customer;
        // A new card: penalties that could not be charged (no card, or every attempt failed) are
        // charged again. A failure here fails the webhook, so Airwallex retries it (idempotent).
        if (status == PaymentConsentStatus.Verified && customer != null && purpose == ConsentPurpose.Penalty)
        {
          var requeued = await penalties.RequeueUncharged(customer.Record.UserId);
          if (requeued.IsFailure()) return requeued.FailureOrDefault()!;
        }

        // The Logto claim gates penalty/habit flows only; the subscription
        // consent is checked against the DB by the subscription engine.
        if (status == PaymentConsentStatus.Verified && customer != null && purpose == ConsentPurpose.Penalty)
        {
          logger.LogInformation("Payment consent verified, updating Logto custom claim for userId: {UserId}", customer.Record.UserId);
          var claimed = await authManagement
            .SetClaim(customer.Record.UserId, LogtoClaims.HasPaymentConsent, "true")
            .Then(_ => new Unit(), Errors.MapNone);
          if (claimed.IsFailure()) return claimed;
        }

        // Only a consent this event changed: an Airwallex retry of the same event
        // stored nothing new, so it sends no second email.
        if (status == PaymentConsentStatus.Verified && customer != null && update!.Changed)
          await notifier.NotifyConsentChanged(
            customer.Record.UserId, linked: true, PurposeLabel(purpose), DateTime.UtcNow);

        return new Unit().ToResult();
      });
  }

  internal static string PurposeLabel(ConsentPurpose purpose)
  {
    return purpose == ConsentPurpose.Subscription ? "Subscription" : "Habit stakes";
  }

  // private Task<Result<Unit>> ProcessPaymentIntentEvent(AirwallexEvent evt)
  // {
  //   var (guid, record, complete) = adapter.ProcessPaymentIntentEvent(evt);
  //   logger.LogInformation(
  //     "Processing payment intent event: {EventName}, RequestId: {RequestId}, Status: {Status}, Complete: {Complete}",
  //     evt.Name, guid, record.Status, complete);
  //
  //   return complete
  //     ? paymentService.CompletePaymentAsync(guid, record).Then(_ => new Unit(), Errors.MapNone)
  //     : paymentService.UpdatePaymentStatusAsync(guid, record).Then(_ => new Unit(), Errors.MapNone);
  // }

  private Task<Result<Unit>> LogUnknownEvent(AirwallexEvent evt)
  {
    logger.LogWarning("Unknown webhook event type: {EventName}", evt.Name);
    return new Unit().ToAsyncResult();
  }
}
