using System.ComponentModel;
using System.Text.Json.Serialization;
using NJsonSchema.Annotations;

namespace App.Error.V1;

[Description("This error means no day of the habit is open to complete or skip now.")]
public class HabitDayNotOpen : IDomainProblem
{
  public HabitDayNotOpen() { }

  public HabitDayNotOpen(string? dayStatus)
  {
    this.DayStatus = dayStatus;
  }

  [JsonIgnore, JsonSchemaIgnore] public string Id { get; } = "habit_day_not_open";
  [JsonIgnore, JsonSchemaIgnore] public string Title { get; } = "Habit Day Not Open";
  [JsonIgnore, JsonSchemaIgnore] public string Version { get; } = "v1";

  [JsonIgnore, JsonSchemaIgnore]
  public string Detail { get; } = "No day of this habit is open now, so it can't be completed or skipped.";

  [Description("How the day that covers now settled: done, missed, skipped, frozen or vacation (more may come). Null when no day covers now")]
  public string? DayStatus { get; }
}
