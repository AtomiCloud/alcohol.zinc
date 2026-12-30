using System.Globalization;
using App.Utility;
using Domain.Habit;
using NodaMoney;

namespace App.Modules.Habit.API.V1;

public static class HabitMapper
{
    // Every habit's day ends at local midnight. Responses keep the old deadline field, as the
    // 23:59 old app builds were sent, in each response's own time format.
    public static readonly TimeOnly DayEnd = new(23, 59);

    public static HabitRes ToRes(this HabitPrincipal h) =>
        new (
            h.Id,
            h.Record.Version,
            h.UserId,
            h.Record.Enabled,
            h.Record.RoutineId,
            h.Record.SortOrder,
            h.Record.Paused,
            h.Record.PictureKey,
            h.Record.ChallengeId,
            h.Record.StartsOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            h.Record.EndsOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        );

    // pictureKey: the habit's own (HabitRecord.PictureKey); versions don't carry it.
    public static HabitVersionRes ToRes(this HabitVersionPrincipal hv, string? pictureKey) =>
        new (
            hv.Id,
            hv.HabitId,
            hv.Version,
            hv.Record.Task,
            hv.Record.DaysOfWeek,
            hv.Record.NotificationTime?.ToStandardTimeFormat(),
            hv.Record.Stake.Amount.ToString("F2", CultureInfo.InvariantCulture),
            (hv.Record.Ratio * 100m).ToString("F1", CultureInfo.InvariantCulture),
            hv.Record.CharityId,
            hv.Record.Timezone,
            DayEnd.ToStandardTimeFormat(),
            hv.Record.HabitTime?.ToString("HH:mm", CultureInfo.InvariantCulture),
            pictureKey
        );

    // With the habit itself: its picture key and, for a challenge habit, its challenge and dates.
    public static HabitVersionRes ToRes(this HabitVersionPrincipal hv, HabitRecord? habit) =>
        hv.ToRes(habit?.PictureKey) with
        {
            ChallengeId = habit?.ChallengeId,
            StartsOn = habit?.StartsOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            EndsOn = habit?.EndsOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };

    public static HabitVersionRecord ToVersionRecord(this CreateHabitReq req) =>
        new ()
        {
            CharityId = req.CharityId == Guid.Empty ? null : req.CharityId,
            Task = req.Task,
            DaysOfWeek = req.DaysOfWeek.Select(HabitReqRules.CanonicalDay).Distinct().ToArray(),
            HabitTime = req.HabitTime?.ToTime(),
            NotificationTime = req.NotificationTime?.ToTime(),
            Stake = new Money(decimal.Parse(req.Stake, CultureInfo.InvariantCulture), Currency.FromCode("USD")),
            Ratio = 1.0m,  // Fixed at 100% - all stake goes to charity
            Timezone = req.Timezone
        };

    public static HabitVersionRecord ToVersionRecord(this UpdateHabitReq req) =>
        new ()
        {
            CharityId = req.CharityId == Guid.Empty ? null : req.CharityId,
            Task = req.Task,
            DaysOfWeek = req.DaysOfWeek.Select(HabitReqRules.CanonicalDay).Distinct().ToArray(),
            HabitTime = req.HabitTime?.ToTime(),
            NotificationTime = req.NotificationTime?.ToTime(),
            // A missing stake is filled from the stored version by the controller.
            Stake = new Money(decimal.Parse(req.Stake ?? "0", CultureInfo.InvariantCulture), Currency.FromCode("USD")),
            Ratio = 1.0m,  // Fixed at 100% - all stake goes to charity
            Timezone = req.Timezone
        };

    public static HabitExecutionRes ToRes(this HabitExecutionPrincipal he) =>
        new (
            he.Id,
            he.HabitVersionId,
            he.Record.Date.ToStandardDateFormat(),
            MapExecutionStatus(he.Record.Status),
            he.Record.CompletedAt?.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            he.Record.Notes,
            false  // PaymentProcessed - not exposed in domain model yet
        );

    public static HabitCheckRes ToRes(this Domain.Check.CheckPrincipal c) =>
        new(c.HabitId.ToString(), c.Record.LocalDate.ToStandardDateFormat(), c.Record.Status.ToString().ToLowerInvariant());

    private static string MapExecutionStatus(ExecutionStatus s) => s switch
    {
        ExecutionStatus.Completed => "succeeded",
        ExecutionStatus.Failed => "failed",
        ExecutionStatus.Skipped => "skip",
        ExecutionStatus.Freeze => "frozen",
        ExecutionStatus.Vacation => "vacation",
        _ => "failed"
    };
  
    public static HabitExecutionSearch ToDomain(this SearchHabitExecutionQuery query) =>
      new ()
      {
        Id = query.Id,
        Date = query.Date?.ToDate(),
        Limit = query.Limit ?? 20,  // Default limit
        Skip = query.Skip ?? 0      // Default skip
      };

    public static HabitSearch ToDomain(this SearchHabitQuery query, string userId) =>
      new()
      {
        Id = query.Id,
        UserId = userId,
        Task = query.Task,
        Enabled = query.Enabled,
        Limit = query.Limit ?? 20, 
        Skip = query.Skip ?? 0
      };

    public static List<Guid> ToDomain(this ReorderHabitsReq req) =>
      req.HabitIds.Select(Guid.Parse).ToList();

    public static ReorderHabitsRes ToRes(this List<Guid> order) =>
      new(order.Select(id => id.ToString()).ToArray());

    public static HabitOverviewSearch ToDomain(this OverviewQuery query, string userId) =>
      new(userId, query.Limit ?? 20, query.Skip ?? 0);
}
