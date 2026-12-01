using Domain.Subscription;
using NodaMoney;

namespace App.Modules.Subscription.Data;

public static class SubscriptionEventMapper
{
  public static SubscriptionEventData ToData(this SubscriptionEventRecord record, string userId)
  {
    return new SubscriptionEventData
    {
      UserId = userId,
      Type = record.Type,
      FromTier = record.FromTier,
      ToTier = record.ToTier,
      AmountCents = record.Amount is { } m ? (long)Math.Round(m.Amount * 100m) : null,
      Currency = record.Amount?.Currency.Code,
      IntentId = record.IntentId,
      ChargeKey = record.ChargeKey,
      OccurredAtUtc = record.OccurredAtUtc
    };
  }

  public static SubscriptionEventRecord ToRecord(this SubscriptionEventData data)
  {
    return new SubscriptionEventRecord
    {
      Type = data.Type,
      FromTier = data.FromTier,
      ToTier = data.ToTier,
      Amount = data is { AmountCents: { } cents, Currency: { } currency }
        ? new Money(cents / 100m, Currency.FromCode(currency))
        : null,
      IntentId = data.IntentId,
      ChargeKey = data.ChargeKey,
      OccurredAtUtc = DateTime.SpecifyKind(data.OccurredAtUtc, DateTimeKind.Utc)
    };
  }

  public static SubscriptionEventPrincipal ToPrincipal(this SubscriptionEventData data)
  {
    return new SubscriptionEventPrincipal { Id = data.Id, UserId = data.UserId, Record = data.ToRecord() };
  }
}
