using System.Net.Mime;
using App.Modules.Common;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Visit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace App.Modules.Visit.API.V1;

[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class VisitController(
  IVisitService visitService,
  IAuthHelper authHelper,
  RecordVisitReqValidator recordValidator
) : AtomiControllerBase(authHelper)
{
  // Records the open on the phone's local date. Safe to repeat: 1 visit per date.
  [Authorize, HttpPost("{userId}")]
  public async Task<ActionResult<VisitStreakRes>> Record(string userId, [FromBody] RecordVisitReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => recordValidator.ValidateAsyncResult(req, "Invalid RecordVisitReq"))
      .ThenAwait(r => visitService.Record(userId, r.Date.ToDate()))
      .Then(s => s.ToRes(), Errors.MapNone);

    return this.ReturnResult(result);
  }

  [Authorize, HttpGet("{userId}/streak")]
  public async Task<ActionResult<VisitStreakRes>> GetStreak(string userId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => visitService.GetStreak(userId))
      .Then(s => s.ToRes(), Errors.MapNone);

    return this.ReturnResult(result);
  }
}
