using Domain.Visit;

namespace App.Modules.Visit.Data;

public static class VisitMapper
{
  public static VisitRecord ToRecord(this VisitData data) => new() { Date = data.Date };

  public static VisitPrincipal ToPrincipal(this VisitData data) => new()
  {
    Id = data.Id,
    UserId = data.UserId,
    CreatedAt = data.CreatedAt,
    Record = data.ToRecord()
  };

  // No ToDomain: Visit has no aggregate (the principal is the full shape).
  // No ToData(record) or update mapper: the owner is not part of the record, and visits
  // are never changed after they are recorded.
}
