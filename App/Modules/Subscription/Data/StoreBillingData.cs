using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;

namespace App.Modules.Subscription.Data;

// One tap on buy: a short reservation, then a pending store payment if the store reports one.
public class SubscriptionCheckoutData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  public int Source { get; set; } // SubscriptionSource

  [MaxLength(32)]
  public required string Tier { get; set; }

  public int Status { get; set; } // CheckoutStatus

  public DateTime Until { get; set; }

  public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

  public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

// A second paid source found while another one held the plan. Kept for support only.
public class SubscriptionConflictData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  public int Source { get; set; } // SubscriptionSource

  [MaxLength(256)]
  public required string TransactionId { get; set; }

  public DateTime OccurredAt { get; set; }

  public bool Resolved { get; set; }
}

// A RevenueCat webhook delivery, by its event id: a repeat of a processed event is skipped.
public class StoreEventData
{
  [Key, MaxLength(128)]
  public required string Id { get; set; }

  [MaxLength(64)]
  public required string Type { get; set; }

  [MaxLength(256)]
  public required string AppUserId { get; set; }

  public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;

  public DateTime? ProcessedAt { get; set; }
}
