using Domain.Protection;

namespace App.Modules.Protection.Data;

public static class ProtectionMapper
{
  // Mutable update: applies the decided state; identity (Id, UserId) never changes.
  public static UserProtectionData ToData(this UserProtectionData data, UserProtectionRecord record)
  {
    data.FreezeCurrent = record.FreezeCurrent;
    data.StarterAllowanceClaimed = record.StarterAllowanceClaimed;
    data.EarningStartsOn = record.EarningStartsOn;
    data.LastEvaluatedWeek = record.LastEvaluatedWeek;
    return data;
  }

  public static UserProtectionRecord ToRecord(this UserProtectionData data)
  {
    return new UserProtectionRecord
    {
      FreezeCurrent = data.FreezeCurrent,
      StarterAllowanceClaimed = data.StarterAllowanceClaimed,
      EarningStartsOn = data.EarningStartsOn,
      LastEvaluatedWeek = data.LastEvaluatedWeek
    };
  }

  public static UserProtectionPrincipal ToPrincipal(this UserProtectionData data)
  {
    return new UserProtectionPrincipal
    {
      UserId = data.UserId,
      Record = data.ToRecord()
    };
  }
}
