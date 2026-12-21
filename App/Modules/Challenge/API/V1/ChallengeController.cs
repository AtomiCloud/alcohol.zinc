using System.Net.Mime;
using App.Error.V1;
using App.Modules.Common;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Challenge;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace App.Modules.Challenge.API.V1;

// Challenges: one shared habit in a circle. Check-ins use the habit endpoints.
[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class ChallengeController(
  IChallengeService service,
  IAuthHelper authHelper,
  CreateChallengeReqValidator createValidator,
  JoinChallengeReqValidator joinValidator
) : AtomiControllerBase(authHelper)
{
  [Authorize, HttpGet("{userId}/slots")]
  public async Task<ActionResult<ChallengeSlotsRes>> Slots(string userId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Slots(userId))
      .ThenAwait(s => service.PersonalHabits(userId).Then(p =>
        new ChallengeSlotsRes(s.Tier, s.Used, s.Limit, s.NextOpensOn?.ToString("yyyy-MM-dd"),
          new PersonalSlotsRes(p.Used, p.Limit == int.MaxValue ? null : p.Limit)), Errors.MapNone));
    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}")]
  public async Task<ActionResult<ChallengeRes>> Create(string userId, [FromBody] CreateChallengeReq req)
  {
    var now = DateTime.UtcNow;
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => createValidator.ValidateAsyncResult(req, "Invalid CreateChallengeReq"))
      .ThenAwait(_ => service.Create(userId, req.CircleId, req.ToRecord(), req.TeamUserIds, req.Habit.ToDomain(), now))
      .ThenAwait(c => service.View(userId, c.Principal.Id, now))
      .Then(v => v?.ToRes(), Errors.MapNone);
    return this.ReturnNullableResult(result, NotFound(Guid.Empty));
  }

  [Authorize, HttpGet("{userId}/{id:guid}")]
  public async Task<ActionResult<ChallengeRes>> Get(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.View(userId, id, DateTime.UtcNow))
      .Then(v => v?.ToRes(), Errors.MapNone);
    return this.ReturnNullableResult(result, NotFound(id));
  }

  // For circle members who were asked; same result and rules as joining both.
  [Authorize, HttpPost("{userId}/{id:guid}/join")]
  public async Task<ActionResult<JoinRes>> Join(string userId, Guid id, [FromBody] JoinChallengeReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => joinValidator.ValidateAsyncResult(req, "Invalid JoinChallengeReq"))
      .ThenAwait(_ => service.Join(userId, id, req.Habit.ToDomain(), DateTime.UtcNow))
      .Then(o => o?.ToRes(), Errors.MapNone);
    return this.ReturnNullableResult(result, NotFound(id));
  }

  [Authorize, HttpPost("{userId}/{id:guid}/decline")]
  public async Task<ActionResult> Decline(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.Decline(userId, id));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  [Authorize, HttpPost("{userId}/{id:guid}/withdraw")]
  public async Task<ActionResult> Withdraw(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.Withdraw(userId, id, DateTime.UtcNow));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  [Authorize, HttpPost("{userId}/{id:guid}/cancel")]
  public async Task<ActionResult> Cancel(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.Cancel(userId, id, DateTime.UtcNow));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  [Authorize, HttpPut("{userId}/{id:guid}/mute")]
  public async Task<ActionResult> Mute(string userId, Guid id, [FromBody] MuteReq req)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.Mute(userId, id, req.Muted));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  [Authorize, HttpGet("{userId}/{id:guid}/history")]
  public async Task<ActionResult<HistoryRes>> History(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.History(userId, id, DateTime.UtcNow))
      .Then(h => h?.ToRes(), Errors.MapNone);
    return this.ReturnNullableResult(result, NotFound(id));
  }

  [Authorize, HttpPost("{userId}/{id:guid}/nudge")]
  public async Task<ActionResult<NudgeRes>> Nudge(string userId, Guid id, [FromBody] NudgeReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Nudge(userId, id, req.TargetUserId, DateTime.UtcNow))
      .Then(d => new NudgeRes(d.ToRes()), Errors.MapNone);
    return this.ReturnResult(result);
  }

  private static EntityNotFound NotFound(Guid id) =>
    new("Challenge Not Found", typeof(ChallengePrincipal), id.ToString());
}
