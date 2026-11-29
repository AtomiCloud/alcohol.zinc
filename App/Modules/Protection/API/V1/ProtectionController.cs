using System.Net.Mime;
using App.Modules.Common;
using App.StartUp.Registry;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Protection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace App.Modules.Protection.API.V1;

[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class ProtectionController(
  IAuthHelper authHelper,
  IFreezeCapService freezeCapService
) : AtomiControllerBase(authHelper)
{
  // FreezePolicy is "starter-weekly-v1" once that policy is active, null before.
  public record ProtectionBalanceRes(string UserId, int Balance, int Cap, string? FreezePolicy = null);

  // Reading the balance reconciles it first (cut to the cap, unclaimed starter freezes granted),
  // so Balance is never above Cap.
  [Authorize, HttpGet("{userId}")]
  public async Task<ActionResult<ProtectionBalanceRes>> GetBalance(string userId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => freezeCapService.Reconcile(userId))
      .Then(b => new ProtectionBalanceRes(userId, b.Balance, b.Cap, b.Policy), Errors.MapNone);

    return this.ReturnResult(result);
  }

  public record AwardWeeklyReq(string UserId);
  public record AwardWeeklyRes(string UserId, int Awards);

  // Admin trigger, kept for compatibility: runs the same bounded per-user evaluation as the
  // hourly worker. Awards is the number of freezes actually credited.
  [Authorize(Policy = AuthPolicies.OnlyAdmin), HttpPost("award-weekly")]
  public async Task<ActionResult<AwardWeeklyRes>> AwardWeekly([FromBody] AwardWeeklyReq req)
  {
    var result = await this.GuardAsync(req.UserId)
      .ThenAwait(_ => freezeCapService.EvaluateWeeks(req.UserId, FreezeWeeklyHostedService.WeeksPerTick))
      .Then(r => new AwardWeeklyRes(req.UserId, r.Credited), Errors.MapNone);

    return this.ReturnResult(result);
  }
}
