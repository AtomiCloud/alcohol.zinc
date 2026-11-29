using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;

namespace App.Modules.Protection.Data;

// One final row per user and week (starter-weekly-v1). Amount is 1 only when a freeze was credited.
public class UserFreezeWeekAwardData
{
  [Key]
  public Guid Id { get; set; }
  public required DateOnly WeekStart { get; set; } // a Sunday

  [MaxLength(64)]
  public required string Timezone { get; set; }

  public required DateTime EvaluatedAtUtc { get; set; }
  public required int Amount { get; set; }
  public required byte Outcome { get; set; } // FreezeWeekOutcome

  // FK + Navigation (grouped at bottom)
  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }
}

// A durable switch, inserted once by a migration (e.g. starter-weekly-v1). Never cached.
public class PolicyActivationData
{
  [Key]
  [MaxLength(64)]
  public required string Key { get; set; }

  public required DateTime ActivatedAtUtc { get; set; }
}
