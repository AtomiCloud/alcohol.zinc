using Domain.Subscription;

namespace App.Modules.Subscription.Data;

public static class StoreBillingMapper
{
  public static SubscriptionCheckoutData ToData(this SubscriptionCheckoutRecord record, string userId) => new()
  {
    UserId = userId,
    Source = (int)record.Source,
    Tier = record.Tier,
    Status = (int)record.Status,
    Until = record.Until
  };

  public static SubscriptionCheckoutData ToData(this SubscriptionCheckoutData data, SubscriptionCheckoutRecord record)
  {
    data.Source = (int)record.Source;
    data.Tier = record.Tier;
    data.Status = (int)record.Status;
    data.Until = record.Until;
    data.UpdatedAt = DateTime.UtcNow;
    return data;
  }

  public static SubscriptionCheckoutRecord ToRecord(this SubscriptionCheckoutData data) => new()
  {
    Source = (SubscriptionSource)data.Source,
    Tier = data.Tier,
    Status = (CheckoutStatus)data.Status,
    Until = DateTime.SpecifyKind(data.Until, DateTimeKind.Utc)
  };

  public static SubscriptionCheckoutPrincipal ToPrincipal(this SubscriptionCheckoutData data) => new()
  {
    Id = data.Id,
    UserId = data.UserId,
    Record = data.ToRecord(),
    CreatedAt = data.CreatedAt
  };

  public static SubscriptionConflictData ToData(this SubscriptionConflictRecord record, string userId) => new()
  {
    UserId = userId,
    Source = (int)record.Source,
    TransactionId = record.TransactionId,
    OccurredAt = record.OccurredAt,
    Resolved = record.Resolved
  };
}
