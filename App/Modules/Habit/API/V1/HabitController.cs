using System.Globalization;
using System.Net.Mime;
using App.Error.V1;
using App.Modules.Common;
using App.StartUp.Options;
using App.StartUp.Registry;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain;
using Domain.Exceptions;
using Domain.Habit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace App.Modules.Habit.API.V1;

[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class HabitController(
    IHabitService service,
    IHabitPauseService pauseService,
    IHabitOverviewService overviewService,
    Domain.Configuration.IConfigurationService configurationService,
    Domain.Allowance.IAllowanceService allowanceService,
    IAuthHelper authHelper,
    CreateHabitReqValidator createHabitReqValidator,
    UpdateHabitReqValidator updateHabitReqValidator,
    SearchHabitQueryValidator searchHabitQueryValidator,
    SearchHabitExecutionQueryValidator searchHabitExecutionQueryValidator,
    SearchOverviewQueryValidator searchOverviewQueryValidator,
    ReorderHabitsReqValidator reorderHabitsReqValidator,
    IOptionsMonitor<StakeOption> stakes
) : AtomiControllerBase(authHelper)
{
  private static InvalidRequestException StakesOff(string field) =>
    new(field, "Money stakes are switched off.");

  // With money stakes off, a new habit can't have a money stake or a charity.
  private Task<Result<HabitVersionRecord>> CreateRecord(CreateHabitReq req)
  {
    var next = req.ToVersionRecord();
    Result<HabitVersionRecord> r = stakes.CurrentValue.Enabled ? next
      : next.Stake.Amount != 0 ? StakesOff("Stake")
      : next.CharityId != null ? StakesOff("CharityId")
      : next;
    return Task.FromResult(r);
  }

  // A missing stake keeps the stored stake and charity. With money stakes off, an update may keep
  // them (sent unchanged or left out) but not add or change them, so old staked habits stay
  // editable and keep their stake for when stakes are switched on again.
  private async Task<Result<HabitVersionRecord>> UpdateRecord(string userId, Guid id, UpdateHabitReq req)
  {
    var next = req.ToVersionRecord();
    if (req.Stake != null && stakes.CurrentValue.Enabled) return next;
    var current = (HabitVersionPrincipal?)await service.GetCurrentHabitVersion(userId, id);
    // Unknown or not the user's: the update itself answers 404.
    if (current == null) return next;
    if (req.Stake == null)
      return next with { Stake = current.Record.Stake, CharityId = current.Record.CharityId };
    if (next.Stake.Amount != current.Record.Stake.Amount) return StakesOff("Stake");
    if (next.CharityId != current.Record.CharityId) return StakesOff("CharityId");
    return next with { Stake = current.Record.Stake };
  }

  [Authorize, HttpGet("{userId}")]
  public async Task<ActionResult<List<HabitVersionRes>>> SearchHabits(string userId, [FromQuery] SearchHabitQuery query)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => searchHabitQueryValidator.ValidateAsyncResult(query, "Invalid Search Habit Query"))
      .ThenAwait(_ => service.SearchHabits(query.ToDomain(userId)))
      .ThenAwait(habits => WithPictures(userId, habits));

    return this.ReturnResult(result);
  }

  [Authorize, HttpGet("{userId}/{id:guid}")]
  public async Task<ActionResult<HabitVersionRes>> GetCurrentHabitVersion(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.GetCurrentHabitVersion(userId, id))
      .ThenAwait(x => WithPicture(userId, x));

    return this.ReturnNullableResult(result, new EntityNotFound(
        "Habit Not Found", typeof(HabitVersionPrincipal), id.ToString()));
  }

  [Authorize, HttpPost("{userId}")]
  public async Task<ActionResult<HabitVersionRes>> Create(string userId, [FromBody] CreateHabitReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => createHabitReqValidator.ValidateAsyncResult(req, "Invalid CreateHabitReq"))
      .ThenAwait(_ => this.CreateRecord(req))
      .ThenAwait(record => service.Create(userId, record, req.RoutineId,
        HabitReqRules.NormalizePictureKey(req.PictureKey)))
      .ThenAwait(h => WithPicture(userId, h))
      .Then(h => h!, Errors.MapNone);

    return this.ReturnResult(result);
  }

  [Authorize, HttpPut("{userId}/{id:guid}")]
  public async Task<ActionResult<HabitVersionRes>> Update(string userId, Guid id, [FromBody] UpdateHabitReq req)
  {
    var result = await this.GuardAsync(userId)
        .ThenAwait(_ => updateHabitReqValidator.ValidateAsyncResult(req, "Invalid UpdateHabitReq"))
        .ThenAwait(validReq => this.UpdateRecord(userId, id, validReq))
        .ThenAwait(record => service.Update(userId, id, record, req.Enabled,
          HabitReqRules.NormalizePictureKey(req.PictureKey)))
        .ThenAwait(h => WithPicture(userId, h));

    return this.ReturnNullableResult(result, new EntityNotFound(
        "Habit Not Found", typeof(HabitVersionPrincipal), id.ToString()));
  }

  // Saves the user's habit order: the listed habits first, then the rest in their current order.
  [Authorize, HttpPut("{userId}/order")]
  public async Task<ActionResult<ReorderHabitsRes>> Reorder(string userId, [FromBody] ReorderHabitsReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => reorderHabitsReqValidator.ValidateAsyncResult(req, "Invalid ReorderHabitsReq"))
      .ThenAwait(validReq => service.Reorder(userId, validReq.ToDomain()))
      .Then(order => order.ToRes(), Errors.MapNone);

    return this.ReturnResult(result);
  }

  // Pauses a habit: it gets no checks (today's open check is removed, as when turning it off),
  // doesn't count toward the plan's habit limit, and its streak starts again after a resume.
  [Authorize, HttpPost("{userId}/{id:guid}/pause")]
  public async Task<ActionResult<HabitRes>> Pause(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => pauseService.Pause(userId, id))
      .Then(h => h?.ToRes(), Errors.MapNone);

    return this.ReturnNullableResult(result, new EntityNotFound(
        "Habit Not Found", typeof(HabitPrincipal), id.ToString()));
  }

  // Resumes a paused habit; 400 tier_insufficient (ent.habits.max) when the plan's limit is reached.
  [Authorize, HttpPost("{userId}/{id:guid}/resume")]
  public async Task<ActionResult<HabitRes>> Resume(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => pauseService.Resume(userId, id))
      .Then(h => h?.ToRes(), Errors.MapNone);

    return this.ReturnNullableResult(result, new EntityNotFound(
        "Habit Not Found", typeof(HabitPrincipal), id.ToString()));
  }

  [Authorize, HttpDelete("{userId}/{id:guid}")]
  public async Task<ActionResult> Delete(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Delete(id, userId));

    return this.ReturnUnitNullableResult(result,
      new EntityNotFound("Habit Not Found", typeof(Domain.Habit.Habit), id.ToString()));
  }

  [Authorize, HttpPost("{userId}/{habitVersionId:guid}/executions")]
  public async Task<ActionResult<HabitExecutionRes>> CompleteHabit(string userId, Guid habitVersionId, [FromBody] CompleteHabitReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.CompleteHabit(userId, habitVersionId, req.Notes))
      .Then(done => done.Execution.ToRes() with { SettledBy = done.SettledBy }, Errors.MapNone);

    return this.ReturnResult(result);
  }

  // Undoes a completion tapped in the app, for a mistaken tap: the day (default: the user's
  // today) is open again. Already open: returned as is. 409 completion_not_undoable when the day
  // was settled another way (Strava, an NFC-tagged habit, a skip or the scheduler), 409
  // habit_day_locked once the day has settled.
  [Authorize, HttpDelete("{userId}/{habitVersionId:guid}/executions")]
  public async Task<ActionResult<HabitCheckRes>> UndoCompletion(string userId, Guid habitVersionId,
    [FromQuery] string? date)
  {
    DateOnly? localDate = null;
    if (date != null)
    {
      if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None,
            out var parsed))
        return this.ReturnResult<HabitCheckRes>(
          new InvalidRequestException("date", "Date must be in the format of yyyy-MM-dd"));
      localDate = parsed;
    }

    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.UndoCompletion(userId, habitVersionId, localDate))
      .Then(check => check.ToRes(), Errors.MapNone);
    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}/{habitVersionId:guid}/executions/skip")]
  public async Task<ActionResult<HabitExecutionRes>> SkipHabit(string userId, Guid habitVersionId, [FromBody] SkipHabitReq req)
  {
    var result = await this.GuardAsync(userId)
      // User-local month window via allowance service
      .ThenAwait(_ => allowanceService.GetUserMonthWindow(userId))
      .ThenAwait(w => service.SkipHabit(userId, habitVersionId, req.Notes, w))
      .Then(execution => execution.ToRes(), Errors.MapNone);

    return this.ReturnResult(result);
  }

  [Authorize, HttpGet("{userId}/executions")]
  public async Task<ActionResult<List<HabitExecutionRes>>> GetDailyExecutions(string userId,
    [FromQuery] SearchHabitExecutionQuery searchHabitExecutionQuery)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => searchHabitExecutionQueryValidator.ValidateAsyncResult(searchHabitExecutionQuery,
        "Invalid SearchHabitExecutionQuery"))
      .ThenAwait(q => service.SearchHabitExecutions(userId, q.ToDomain()))
      .Then(executions => executions.Select(e => e.ToRes()).ToList(),
        Errors.MapNone);
    return this.ReturnResult(result);
  }

  // A version doesn't carry its habit's picture key: read the habits' keys in one query.
  private Task<Result<List<HabitVersionRes>>> WithPictures(string userId, List<HabitVersionPrincipal> versions) =>
    service.GetHabits(userId, versions.Select(v => v.HabitId).Distinct().ToList())
      .Then(habits =>
      {
        var byId = habits.ToDictionary(h => h.Id, h => h.Record);
        return versions.Select(v => v.ToRes(byId.GetValueOrDefault(v.HabitId))).ToList();
      }, Errors.MapNone);

  private Task<Result<HabitVersionRes?>> WithPicture(string userId, HabitVersionPrincipal? version) =>
    version == null
      ? Task.FromResult<Result<HabitVersionRes?>>((HabitVersionRes?)null)
      : WithPictures(userId, [version]).Then(res => (HabitVersionRes?)res[0], Errors.MapNone);

  [Authorize, HttpGet("{userId}/overview")]
  public async Task<ActionResult<HabitOverviewResponse>> GetOverview(string userId, [FromQuery] OverviewQuery query)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => searchOverviewQueryValidator.ValidateAsyncResult(query, "Invalid Overview Query"))
      .Then(q => q.ToDomain(userId), Errors.MapNone)
      .ThenAwait(search => overviewService.GetOverview(search, EntitlementKeys.SkipsMonthly))
      .Then(summary => summary.ToRes(), Errors.MapNone);

    return this.ReturnResult(result);
  }
}
