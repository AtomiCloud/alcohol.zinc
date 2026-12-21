using System.Net.Mime;
using App.Error.V1;
using App.Modules.Common;
using App.StartUp.Services;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Challenge;
using Domain.Circle;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace App.Modules.Challenge.API.V1;

// Circles: create, invite, owner links, and joining (the circle alone, or with a challenge).
[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class CircleController(
  ICircleService service,
  IChallengeService challenges,
  IAuthHelper authHelper,
  CreateCircleReqValidator createValidator,
  UpdateCircleReqValidator updateValidator,
  JoinReqValidator joinValidator
) : AtomiControllerBase(authHelper)
{
  // Pending invites to me, then my circles with their upcoming, active and closing challenges.
  [Authorize, HttpGet("{userId}")]
  public async Task<ActionResult<CircleListRes>> List(string userId)
  {
    var now = DateTime.UtcNow;
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Overview(userId, now))
      .ThenAwait(o => challenges.Summaries(userId, null, now).Then(s => new CircleListRes(
        o.Invites.Select(i => i.ToRes()).ToList(),
        o.Circles.Select(c => c.ToCardRes(userId, s)).ToList()), Errors.MapNone));
    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}")]
  public async Task<ActionResult<CircleRes>> Create(string userId, [FromBody] CreateCircleReq req)
  {
    var now = DateTime.UtcNow;
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => createValidator.ValidateAsyncResult(req, "Invalid CreateCircleReq"))
      .ThenAwait(_ => service.Create(userId, new CircleRecord { Name = req.Name }, req.InviteUserIds ?? [], now))
      .ThenAwait(c => this.Page(userId, c.Id, now));
    return this.ReturnNullableResult(result, NotFound(Guid.Empty));
  }

  [Authorize, HttpGet("{userId}/{circleId:guid}")]
  public async Task<ActionResult<CircleRes>> Get(string userId, Guid circleId)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => this.Page(userId, circleId, DateTime.UtcNow));
    return this.ReturnNullableResult(result, NotFound(circleId));
  }

  [Authorize, HttpPut("{userId}/{circleId:guid}")]
  public async Task<ActionResult<CircleRes>> Rename(string userId, Guid circleId, [FromBody] UpdateCircleReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => updateValidator.ValidateAsyncResult(req, "Invalid UpdateCircleReq"))
      .ThenAwait(_ => service.Update(userId, circleId, new CircleRecord { Name = req.Name }))
      .ThenAwait(c => c == null
        ? Task.FromResult<Result<CircleRes?>>((CircleRes?)null)
        : this.Page(userId, circleId, DateTime.UtcNow));
    return this.ReturnNullableResult(result, NotFound(circleId));
  }

  // Owner only. People already in the circle or already invited are skipped.
  [Authorize, HttpPost("{userId}/{circleId:guid}/invites")]
  public async Task<ActionResult<CircleInvitesRes>> Invite(string userId, Guid circleId, [FromBody] InviteCircleReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Invite(userId, circleId, req.UserIds ?? [], req.ChallengeId, DateTime.UtcNow))
      .Then(xs => new CircleInvitesRes(xs.Select(i => i.ToPendingRes()).ToList()), Errors.MapNone);
    return this.ReturnResult(result);
  }

  [Authorize, HttpDelete("{userId}/{circleId:guid}/invites/{inviteId:guid}")]
  public async Task<ActionResult> CancelInvite(string userId, Guid circleId, Guid inviteId)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.CancelInvite(userId, circleId, inviteId));
    return this.ReturnUnitNullableResult(result,
      new EntityNotFound("Circle Invite Not Found", typeof(CircleInvitePrincipal), inviteId.ToString()));
  }

  // Owner only: the live link (made when there is none). challengeId makes it a combined link.
  [Authorize, HttpGet("{userId}/{circleId:guid}/link")]
  public async Task<ActionResult<CircleLinkRes>> GetLink(string userId, Guid circleId, [FromQuery] Guid? challengeId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.GetLink(userId, circleId, challengeId, DateTime.UtcNow))
      .Then(l => l.ToRes(), Errors.MapNone);
    return this.ReturnResult(result);
  }

  // Owner only: every old link of the circle stops working at once.
  [Authorize, HttpPost("{userId}/{circleId:guid}/link/reset")]
  public async Task<ActionResult<CircleLinkRes>> ResetLink(string userId, Guid circleId, [FromQuery] Guid? challengeId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.ResetLink(userId, circleId, challengeId, DateTime.UtcNow))
      .Then(l => l.ToRes(), Errors.MapNone);
    return this.ReturnResult(result);
  }

  // Public (argon's link page): the circle name only, never members. 404 without a reason for an
  // unknown, expired or reset code, so codes can't be probed. Rate limited per client.
  [AllowAnonymous, EnableRateLimiting(RateLimitService.PublicLink), HttpGet("link/{code}/preview")]
  public async Task<ActionResult<LinkPreviewRes>> PreviewLink(string code)
  {
    var result = await service.PreviewLink(code, DateTime.UtcNow);
    if (result.IsSuccess() && result.Get() is { } p) return this.Ok(new LinkPreviewRes(p.CircleName, p.ExpiresAtUtc));
    if (result.IsFailure()) throw result.FailureOrDefault();
    return this.NotFound();
  }

  [Authorize, HttpGet("{userId}/invites/{inviteId:guid}")]
  public async Task<ActionResult<JoinPreviewRes>> PreviewInvite(string userId, Guid inviteId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Preview(userId, new JoinTicket(inviteId, null), DateTime.UtcNow))
      .Then(p => p.ToRes(userId), Errors.MapNone);
    return this.ReturnResult(result);
  }

  [Authorize, HttpGet("{userId}/link/{code}")]
  public async Task<ActionResult<JoinPreviewRes>> PreviewCode(string userId, string code)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Preview(userId, new JoinTicket(null, code), DateTime.UtcNow))
      .Then(p => p.ToRes(userId), Errors.MapNone);
    return this.ReturnResult(result);
  }

  // Join the circle only (challenge null), or the circle and its challenge in one step.
  [Authorize, HttpPost("{userId}/join")]
  public async Task<ActionResult<JoinRes>> Join(string userId, [FromBody] JoinReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => joinValidator.ValidateAsyncResult(req, "Invalid JoinReq"))
      .ThenAwait(_ => service.Join(userId, new JoinTicket(req.InviteId, req.Code), req.Challenge?.ChallengeId,
        req.Challenge?.Habit.ToDomain(), DateTime.UtcNow))
      .Then(o => o.ToRes(), Errors.MapNone);
    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}/invites/{inviteId:guid}/decline")]
  public async Task<ActionResult> Decline(string userId, Guid inviteId)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.DeclineInvite(userId, inviteId));
    return this.ReturnUnitNullableResult(result,
      new EntityNotFound("Circle Invite Not Found", typeof(CircleInvitePrincipal), inviteId.ToString()));
  }

  private async Task<Result<CircleRes?>> Page(string userId, Guid circleId, DateTime now)
  {
    var circle = await service.Get(userId, circleId);
    if (circle.IsFailure()) return circle.FailureOrDefault();
    if (circle.Get() is not { } c) return (CircleRes?)null;
    var pending = await service.PendingInvites(userId, c, now);
    if (pending.IsFailure()) return pending.FailureOrDefault();
    var summaries = await challenges.Summaries(userId, circleId, now);
    if (summaries.IsFailure()) return summaries.FailureOrDefault();
    return c.ToRes(userId, pending.Get(), summaries.Get());
  }

  private static EntityNotFound NotFound(Guid id) =>
    new("Circle Not Found", typeof(CirclePrincipal), id.ToString());
}
