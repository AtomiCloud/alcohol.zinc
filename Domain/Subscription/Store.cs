using CSharp_Result;

namespace Domain.Subscription;

// Why a plan ended, for the app's explanation. Stored as snake_case strings.
public static class SubscriptionEndReasons
{
  public const string Expired = "expired";     // ran out after renewal was turned off
  public const string Billing = "billing";     // the store gave up on a failed payment
  public const string Refunded = "refunded";   // the store refunded the payment
  public const string Revoked = "revoked";     // the store ended access without a refund (support, family sharing)
  public const string Paused = "paused";       // a Google Play pause started
}

// One store subscription as RevenueCat reports it (REST API v1 subscriber.subscriptions).
public record StoreSubscription
{
  public required string ProductId { get; init; }    // pro_monthly (Google may report pro_monthly:monthly)
  public required SubscriptionSource Source { get; init; }
  public required DateTime PurchasedAt { get; init; }
  public DateTime? ExpiresAt { get; init; }
  public DateTime? GraceEndsAt { get; init; }
  public DateTime? UnsubscribedAt { get; init; }       // renewal turned off
  public DateTime? BillingIssueAt { get; init; }
  public DateTime? RefundedAt { get; init; }
  public DateTime? AutoResumeAt { get; init; }         // Google Play pause: when it renews again
  public string? TransactionId { get; init; }
}

// A RevenueCat customer: the paid tier each entitlement grants (entitlement id = tier key) and the
// store subscription behind it.
public record StoreCustomer
{
  // Entitlement id (= tier) -> product id that grants it.
  public required IReadOnlyDictionary<string, string> Entitlements { get; init; }

  // Product id -> subscription.
  public required IReadOnlyDictionary<string, StoreSubscription> Subscriptions { get; init; }
}

// What RevenueCat says about the user's store plan right now.
public record StoreSnapshot
{
  public required string Tier { get; init; }
  public required SubscriptionSource Source { get; init; }
  public required string ProductId { get; init; }
  public required SubscriptionStatus Status { get; init; } // Active, Grace or Cancelled
  public required DateTime PeriodStart { get; init; }
  public required DateTime PeriodEnd { get; init; }
  public required bool AutoRenew { get; init; }
  public DateTime? GraceEndsAt { get; init; }
  public bool BillingRetry { get; init; }
  public DateTime? PauseAt { get; init; }
  public DateTime? ResumeAt { get; init; }
  public string? EndReason { get; init; }
  public string? TransactionId { get; init; }

  public bool HasAccess => this.Status is SubscriptionStatus.Active or SubscriptionStatus.Grace;

  // Still the user's billing even without access: the store is retrying or the plan is paused.
  public bool Holds => this.HasAccess || this.BillingRetry || this.ResumeAt != null;
}

public static class StoreState
{
  // Stores retry a failed payment for up to 60 days (Google account hold, Apple billing retry).
  public static readonly TimeSpan MaxRetry = TimeSpan.FromDays(60);

  // The store plan that counts: one from the store that already bills the user (prefer), else the
  // one with access (the dearer one while a plan change overlaps), else the latest to end.
  public static StoreSnapshot? From(StoreCustomer customer, ISubscriptionPlanProvider plans, DateTime nowUtc,
    SubscriptionSource? prefer = null) =>
    All(customer, plans, nowUtc)
      .OrderByDescending(s => s.Source == prefer && s.Holds)
      .ThenByDescending(s => s.HasAccess)
      .ThenByDescending(s => s.HasAccess ? plans.GetPlan(s.Tier).Get().Price.Amount : 0m)
      .ThenByDescending(s => s.PeriodEnd)
      .FirstOrDefault();

  // Every store plan RevenueCat knows for the customer. Only entitlements that name a paid tier count.
  public static List<StoreSnapshot> All(StoreCustomer customer, ISubscriptionPlanProvider plans, DateTime nowUtc) =>
    customer.Entitlements
      .Where(e => e.Key != SubscriptionService.FreeTier && plans.GetPlan(e.Key).IsSuccess())
      .Select(e => (Tier: e.Key, Sub: Find(customer, e.Value)))
      .Where(c => c.Sub?.ExpiresAt != null)
      .Select(c => Snapshot(c.Tier, c.Sub!, nowUtc))
      .ToList();

  private static StoreSubscription? Find(StoreCustomer customer, string productId)
  {
    if (customer.Subscriptions.TryGetValue(productId, out var sub)) return sub;
    var bare = productId.Split(':')[0];
    return customer.Subscriptions.TryGetValue(bare, out sub) ? sub : null;
  }

  private static StoreSnapshot Snapshot(string tier, StoreSubscription sub, DateTime now)
  {
    var expires = sub.ExpiresAt!.Value;
    var inPeriod = now < expires && sub.RefundedAt == null;
    var inGrace = !inPeriod && sub.RefundedAt == null && sub.GraceEndsAt > now;
    var paused = sub.AutoResumeAt > now;
    var retrying = !inPeriod && !inGrace && !paused && sub.RefundedAt == null && sub.BillingIssueAt != null
                   && sub.UnsubscribedAt == null && now < expires + MaxRetry;

    var status = inPeriod ? SubscriptionStatus.Active
      : inGrace ? SubscriptionStatus.Grace
      : SubscriptionStatus.Cancelled;

    string? endReason = null;
    if (status == SubscriptionStatus.Cancelled && !retrying)
      endReason = sub.RefundedAt != null ? SubscriptionEndReasons.Refunded
        : paused ? SubscriptionEndReasons.Paused
        : sub.BillingIssueAt != null && sub.UnsubscribedAt == null ? SubscriptionEndReasons.Billing
        : SubscriptionEndReasons.Expired;

    return new StoreSnapshot
    {
      Tier = tier,
      Source = sub.Source,
      ProductId = sub.ProductId.Split(':')[0],
      Status = status,
      PeriodStart = sub.PurchasedAt,
      PeriodEnd = expires,
      AutoRenew = sub.UnsubscribedAt == null && !paused,
      GraceEndsAt = inGrace ? sub.GraceEndsAt : null,
      BillingRetry = retrying,
      PauseAt = paused && inPeriod ? expires : null,
      ResumeAt = paused ? sub.AutoResumeAt : null,
      EndReason = endReason,
      TransactionId = sub.TransactionId
    };
  }
}

// What a RevenueCat webhook adds to the REST state: facts only the event knows.
public record StoreEventHint
{
  public required string Type { get; init; }           // INITIAL_PURCHASE, PRODUCT_CHANGE, ...
  public required DateTime OccurredAt { get; init; }   // event_timestamp_ms
  public string? NewProductId { get; init; }           // PRODUCT_CHANGE
  public string? CancelReason { get; init; }           // CANCELLATION
  public string? ExpirationReason { get; init; }       // EXPIRATION
  public string? OriginalTransactionId { get; init; }
}

// Port over RevenueCat's REST API (v1 GET /subscribers/{app_user_id}).
public interface IStoreCustomerApi
{
  bool Enabled { get; }

  // Whether RevenueCat Test Store purchases count (test landscapes only).
  bool TestStore { get; }

  // testStoreAs: the store a Test Store purchase stands for. RevenueCat doesn't say which phone made it.
  Task<Result<StoreCustomer>> Get(string userId, SubscriptionSource testStoreAs);
}

// Checkout attempts ---------------------------------------------------------

public enum CheckoutStatus
{
  Started,   // the user tapped buy: a short reservation against a second source
  Pending,   // the store reported a pending payment (Ask to Buy, Google pending)
  Completed, // a paid plan arrived
  Closed     // cancelled, failed, dismissed or expired
}

public record SubscriptionCheckoutRecord
{
  public required SubscriptionSource Source { get; init; }
  public required string Tier { get; init; }
  public required CheckoutStatus Status { get; init; }

  // Started: the reservation's end. Pending: when zinc stops waiting (Apple 24 hours).
  public required DateTime Until { get; init; }
}

public record SubscriptionCheckoutPrincipal
{
  public required Guid Id { get; init; }
  public required string UserId { get; init; }
  public required SubscriptionCheckoutRecord Record { get; init; }
  public required DateTime CreatedAt { get; init; }

  // Blocks a purchase through another source.
  public bool Live(DateTime nowUtc) =>
    this.Record.Status is CheckoutStatus.Started or CheckoutStatus.Pending && this.Record.Until > nowUtc;
}

public interface ISubscriptionCheckoutRepository
{
  Task<Result<SubscriptionCheckoutPrincipal>> Create(string userId, SubscriptionCheckoutRecord record);

  Task<Result<SubscriptionCheckoutPrincipal?>> Get(Guid id);

  Task<Result<SubscriptionCheckoutPrincipal>> Update(Guid id, SubscriptionCheckoutRecord record);

  // The user's newest attempt that is Started or Pending, live or not (an expired Pending is the
  // "no purchase was confirmed" notice).
  Task<Result<SubscriptionCheckoutPrincipal?>> GetOpen(string userId);

  // Marks every open attempt of the user Completed (a paid plan arrived).
  Task<Result<Unit>> CompleteOpen(string userId);
}

// Overlaps ------------------------------------------------------------------

// A second paid source found while another one holds the plan. Kept apart from the plan row and
// flagged for support; zinc never switches or cancels either payment itself.
public record SubscriptionConflictRecord
{
  public required SubscriptionSource Source { get; init; }
  public required string TransactionId { get; init; }
  public required DateTime OccurredAt { get; init; }
  public required bool Resolved { get; init; }
}

public interface ISubscriptionConflictRepository
{
  // Idempotent on (Source, TransactionId): a repeat returns false.
  Task<Result<bool>> Create(string userId, SubscriptionConflictRecord record);

  Task<Result<bool>> HasOpen(string userId);
}

// Webhook deliveries ---------------------------------------------------------

public interface IStoreEventRepository
{
  // True when the event still needs processing: new, or a failed earlier delivery of it.
  Task<Result<bool>> Begin(string eventId, string type, string appUserId);

  Task<Result<Unit>> Done(string eventId);
}

public class SubscriptionSourceConflictException(SubscriptionSource holder, SubscriptionSource requested)
  : Exception($"The plan is already billed through {holder}; {requested} can't start another")
{
  public SubscriptionSource Holder { get; } = holder;
  public SubscriptionSource Requested { get; } = requested;
}

public class StoreUnavailableException()
  : Exception("Store billing is not configured");
