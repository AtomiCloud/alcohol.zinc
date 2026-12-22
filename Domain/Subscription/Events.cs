using CSharp_Result;
using NodaMoney;

namespace Domain.Subscription;

// What happened to a user's subscription. Stored as snake_case strings.
public static class SubscriptionEventTypes
{
  public const string Subscribed = "subscribed";                  // a new (or renewed after it ended) plan, charged
  public const string Upgraded = "upgraded";                      // an immediate move to a dearer plan, prorated
  public const string Renewed = "renewed";                        // the period rolled on the same plan, charged
  public const string DowngradeScheduled = "downgrade_scheduled"; // a cheaper plan from the period end
  public const string DowngradeApplied = "downgrade_applied";     // the period rolled onto the cheaper plan, charged
  public const string CancelScheduled = "cancel_scheduled";       // the plan ends at the period end
  public const string ChangeUndone = "change_undone";             // a scheduled downgrade or cancel was taken back
  public const string PaymentFailed = "payment_failed";           // a renewal charge failed: grace started
  public const string GraceRecovered = "grace_recovered";         // a grace retry was paid: the period rolled
  public const string Cancelled = "cancelled";                    // a scheduled cancel landed: now on Free
  public const string Lapsed = "lapsed";                          // grace ran out unpaid: now on Free
  public const string Refunded = "refunded";                      // the store refunded the plan: now on Free
  public const string Revoked = "revoked";                        // the store ended access without a refund
  public const string Paused = "paused";                          // a Google Play pause started: Free until it resumes
}

public record SubscriptionEventRecord
{
  public required string Type { get; init; }
  public string? FromTier { get; init; }
  public string? ToTier { get; init; }

  // The charge, when one was made or attempted.
  public Money? Amount { get; init; }
  public string? IntentId { get; init; }  // Airwallex payment intent
  public string? ChargeKey { get; init; } // our idempotency key for the charge

  public required DateTime OccurredAtUtc { get; init; }
}

public record SubscriptionEventPrincipal
{
  public required Guid Id { get; init; }
  public required string UserId { get; init; }
  public required SubscriptionEventRecord Record { get; init; }
}

public record SubscriptionEventSearch
{
  public required string UserId { get; init; }
  public int Limit { get; init; } = 20;
  public int Skip { get; init; }
}

// Append-only history of subscription changes.
public interface ISubscriptionEventRepository
{
  Task<Result<SubscriptionEventPrincipal>> Create(string userId, SubscriptionEventRecord record);

  // Newest first.
  Task<Result<List<SubscriptionEventPrincipal>>> Search(SubscriptionEventSearch search);
}
