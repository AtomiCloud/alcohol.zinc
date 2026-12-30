using App.Modules.Common;
using App.StartUp.Options;
using App.StartUp.Services.Auth;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace App.Modules.System;

// What this landscape has switched on. Apps treat a missing field as off.
public record FeaturesRes(bool Quests, bool Stakes);

[ApiVersion(1.0)]
[ApiController]
[Route("api/v{version:apiVersion}/[controller]")]
public class FeatureController(
  IOptionsSnapshot<QuestOption> quest,
  IOptionsSnapshot<StakeOption> stakes,
  IAuthHelper h) : AtomiControllerBase(h)
{
  // Public: the app reads it before sign-in (an invite opened on a fresh install), and so does argon.
  [AllowAnonymous, HttpGet]
  public ActionResult<FeaturesRes> Get() => this.Ok(new FeaturesRes(quest.Value.Enabled, stakes.Value.Enabled));
}
