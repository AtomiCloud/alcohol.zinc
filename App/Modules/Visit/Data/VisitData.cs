using System.ComponentModel.DataAnnotations;
using App.Modules.Users.Data;

namespace App.Modules.Visit.Data;

// One row per user and local date. (UserId, Date) is unique in the database.
public class VisitData
{
  [Key]
  public Guid Id { get; set; }

  public required DateOnly Date { get; set; }

  public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

  // Foreign Key
  [MaxLength(128)]
  public required string UserId { get; set; }
  public virtual UserData? User { get; set; }
}
