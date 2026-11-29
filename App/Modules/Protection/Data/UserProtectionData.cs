using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;

namespace App.Modules.Protection.Data;

public class UserProtectionData
{
  [Key] public Guid Id { get; set; }
  public required int FreezeCurrent { get; set; }
  public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

  // starter-weekly-v1 policy state: the lifetime starter allowance granted (0, 3 or 5), the first
  // Sunday that can earn, and the last week with a final award row.
  public int StarterAllowanceClaimed { get; set; }
  public DateOnly? EarningStartsOn { get; set; }
  public DateOnly? LastEvaluatedWeek { get; set; }

  // FK + Navigation (grouped at bottom)
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }
}
