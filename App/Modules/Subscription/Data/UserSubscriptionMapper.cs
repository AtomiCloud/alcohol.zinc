using Domain.Subscription;

namespace App.Modules.Subscription.Data;

public static class UserSubscriptionMapper
{
  public static UserSubscriptionPrincipal ToPrincipal(this UserSubscriptionData data)
  {
    return new UserSubscriptionPrincipal
    {
      Id = data.Id,
      Record = new UserSubscriptionRecord
      {
        UserId = data.UserId,
        Source = (SubscriptionSource)data.Source,
        StoreTransactionId = data.StoreTransactionId,
        StoreProductId = data.StoreProductId,
        StoreEventAt = data.StoreEventAt,
        GraceEndsAt = data.GraceEndsAt,
        BillingRetry = data.BillingRetry,
        PauseAt = data.PauseAt,
        ResumeAt = data.ResumeAt,
        EndReason = data.EndReason,
        Tier = data.Tier,
        Status = (SubscriptionStatus)data.Status,
        PeriodStart = data.PeriodStart,
        PeriodEnd = data.PeriodEnd,
        CancelAtPeriodEnd = data.CancelAtPeriodEnd,
        NextTier = data.NextTier,
        KeepHabitIds = data.KeepHabitIds,
        LastChargeIntentId = data.LastChargeIntentId,
        LastChargeKey = data.LastChargeKey,
        RenewingUntil = data.RenewingUntil
      },
      CreatedAt = data.CreatedAt,
      UpdatedAt = data.UpdatedAt
    };
  }

  public static UserSubscriptionData ToData(this UserSubscriptionRecord record)
  {
    var now = DateTime.UtcNow;
    return new UserSubscriptionData
    {
      Id = Guid.NewGuid(),
      UserId = record.UserId,
      Source = (int)record.Source,
      StoreTransactionId = record.StoreTransactionId,
      StoreProductId = record.StoreProductId,
      StoreEventAt = record.StoreEventAt,
      GraceEndsAt = record.GraceEndsAt,
      BillingRetry = record.BillingRetry,
      PauseAt = record.PauseAt,
      ResumeAt = record.ResumeAt,
      EndReason = record.EndReason,
      Tier = record.Tier,
      Status = (int)record.Status,
      PeriodStart = record.PeriodStart,
      PeriodEnd = record.PeriodEnd,
      CancelAtPeriodEnd = record.CancelAtPeriodEnd,
      NextTier = record.NextTier,
      KeepHabitIds = record.KeepHabitIds?.ToList(),
      LastChargeIntentId = record.LastChargeIntentId,
      LastChargeKey = record.LastChargeKey,
      RenewingUntil = record.RenewingUntil,
      CreatedAt = now,
      UpdatedAt = now
    };
  }
}
