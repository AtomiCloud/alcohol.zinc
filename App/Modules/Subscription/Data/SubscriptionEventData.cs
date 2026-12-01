using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;

namespace App.Modules.Subscription.Data;

// One subscription change. Append-only; deleted with the user's account.
public class SubscriptionEventData
{
  [Key]
  public Guid Id { get; set; }

  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }

  [MaxLength(32)]
  public required string Type { get; set; }

  [MaxLength(32)]
  public string? FromTier { get; set; }

  [MaxLength(32)]
  public string? ToTier { get; set; }

  public long? AmountCents { get; set; }

  [MaxLength(3)]
  public string? Currency { get; set; }

  [MaxLength(256)]
  public string? IntentId { get; set; }

  [MaxLength(256)]
  public string? ChargeKey { get; set; }

  public DateTime OccurredAtUtc { get; set; }
}
