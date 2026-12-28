using System.Net.Mime;
using App.Error.V1;
using App.Modules.Common;
using App.StartUp.Options;
using App.StartUp.Services;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Challenge;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace App.Modules.Challenge.API.V1;

// Friend quests: one shared habit, one group streak. Check-ins use the habit endpoints.
[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class ChallengeController(
  IChallengeService service,
  IAuthHelper authHelper,
  IOptionsMonitor<QuestOption> quest
) : AtomiControllerBase(authHelper)
{
  // My quests, and the ones I asked to join, newest first.
  [Authorize, HttpGet("{userId}")]
  public async Task<ActionResult<ChallengeListRes>> List(string userId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.List(userId, DateTime.UtcNow))
      .Then(l => new ChallengeListRes(l.Select(v => v.ToRes()).ToList()), Errors.MapNone);
    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}")]
  public async Task<ActionResult<ChallengeRes>> Create(string userId, [FromBody] CreateChallengeReq req)
  {
    var now = DateTime.UtcNow;
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Create(userId, req.ToRecord(), req.Timezone, req.ShareDone, now))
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

  // Host only. Name, cover and Auto let people in change any time; the rest lock at the start.
  [Authorize, HttpPut("{userId}/{id:guid}")]
  public async Task<ActionResult<ChallengeRes>> Update(string userId, Guid id, [FromBody] UpdateChallengeReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Update(userId, id, req.ToRecord()))
      .ThenAwait(c => c == null
        ? Task.FromResult<Result<QuestView?>>((QuestView?)null)
        : service.View(userId, id, DateTime.UtcNow))
      .Then(v => v?.ToRes(), Errors.MapNone);
    return this.ReturnNullableResult(result, NotFound(id));
  }

  // My own settings: mute, own goal, Strava consent ("Share my done tick").
  [Authorize, HttpPut("{userId}/{id:guid}/me")]
  public async Task<ActionResult> UpdateMe(string userId, Guid id, [FromBody] UpdateMeReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.UpdateMe(userId, id, req.Muted, req.OwnGoal, req.ClearOwnGoal == true, req.ShareDone));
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

  // My own share link (every member has one, for 7 days).
  [Authorize, HttpGet("{userId}/{id:guid}/link")]
  public async Task<ActionResult<LinkRes>> Link(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Link(userId, id, DateTime.UtcNow))
      .Then(l => l?.ToRes(quest.CurrentValue.LinkBase), Errors.MapNone);
    return this.ReturnNullableResult(result, NotFound(id));
  }

  [Authorize, HttpPost("{userId}/{id:guid}/requests/{askerUserId}/let-in")]
  public async Task<ActionResult> LetIn(string userId, Guid id, string askerUserId)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.LetIn(userId, id, askerUserId, DateTime.UtcNow));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  [Authorize, HttpPost("{userId}/{id:guid}/requests/{askerUserId}/not-now")]
  public async Task<ActionResult> NotNow(string userId, Guid id, string askerUserId)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.NotNow(userId, id, askerUserId));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  // Asks friends straight from the invite sheet: each gets "Mia asks you" in Inbox, on their
  // Friends tab and as a push (once per quest). Friends only; others are skipped.
  [Authorize, HttpPost("{userId}/{id:guid}/ask")]
  public async Task<ActionResult<AskFriendsRes>> AskFriends(string userId, Guid id, [FromBody] AskFriendsReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.AskFriends(userId, id, req.UserIds ?? [], DateTime.UtcNow))
      .Then(n => n is { } asked ? new AskFriendsRes(asked) : null, Errors.MapNone);
    return this.ReturnNullableResult(result, NotFound(id));
  }

  // The quests friends asked me to join, still open to me, newest first.
  [Authorize, HttpGet("{userId}/asks")]
  public async Task<ActionResult<QuestAsksRes>> ListAsks(string userId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.ListAsks(userId, DateTime.UtcNow))
      .Then(l => new QuestAsksRes(l.Select(a => a.ToRes()).ToList()), Errors.MapNone);
    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}/asks/{askId:guid}/not-now")]
  public async Task<ActionResult> NotNowAsk(string userId, Guid askId)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.NotNowAsk(userId, askId));
    return this.ReturnUnitNullableResult(result, NotFound(askId));
  }

  [Authorize, HttpPost("{userId}/{id:guid}/leave")]
  public async Task<ActionResult> Leave(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.Leave(userId, id, DateTime.UtcNow));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  // Host only, before anyone joined.
  [Authorize, HttpPost("{userId}/{id:guid}/cancel")]
  public async Task<ActionResult> Cancel(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.Cancel(userId, id));
    return this.ReturnUnitNullableResult(result, NotFound(id));
  }

  // "Go again": the same friends, goal and streak, from tomorrow. Repeating returns the same quest.
  [Authorize, HttpPost("{userId}/{id:guid}/again")]
  public async Task<ActionResult<GoAgainRes>> GoAgain(string userId, Guid id)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.GoAgain(userId, id, DateTime.UtcNow))
      .Then(n => n is { } next ? new GoAgainRes(next) : null, Errors.MapNone);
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

  // The join screen for a link.
  [Authorize, HttpGet("{userId}/link/{code}")]
  public async Task<ActionResult<JoinPreviewRes>> Preview(string userId, string code)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Preview(userId, code, DateTime.UtcNow))
      .Then(p => p.ToRes(), Errors.MapNone);
    return this.ReturnResult(result);
  }

  // Joins (or asks to join, when the host lets people in). Repeating returns the same result.
  [Authorize, HttpPost("{userId}/join")]
  public async Task<ActionResult<JoinRes>> Join(string userId, [FromBody] JoinReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Join(userId, req.Code, req.Timezone, req.ShareDone, DateTime.UtcNow))
      .Then(o => o.ToRes(), Errors.MapNone);
    return this.ReturnResult(result);
  }

  // Public (argon's page <Quest:LinkBase>{code}): the inviter's username and the quest, never other
  // names. 404 for an unknown code, 410 only when the link has expired, 409 once the quest ended.
  // Rate limited per client.
  [AllowAnonymous, EnableRateLimiting(RateLimitService.PublicLink), HttpGet("link/{code}/preview")]
  public async Task<ActionResult<LinkPreviewRes>> PreviewLink(string code)
  {
    var result = await service.PreviewLink(code, DateTime.UtcNow);
    if (result.IsSuccess()) return result.Get() is { } p ? this.Ok(p.ToRes()) : this.NotFound();
    return result.FailureOrDefault() switch
    {
      ChallengeException { Error: ChallengeError.InviteExpired } => this.StatusCode(StatusCodes.Status410Gone),
      ChallengeException => this.StatusCode(StatusCodes.Status409Conflict), // the quest ended
      var e => throw e,
    };
  }

  private static EntityNotFound NotFound(Guid id) =>
    new("Quest Not Found", typeof(ChallengePrincipal), id.ToString());
}
