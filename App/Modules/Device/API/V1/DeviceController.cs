using System.Net.Mime;
using App.Error.V1;
using App.Modules.Challenge.API.V1;
using App.Modules.Common;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Device;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace App.Modules.Device.API.V1;

// The phone's push token: register on every launch and token refresh, remove on sign out.
[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class DeviceController(IDeviceService service, IAuthHelper authHelper) : AtomiControllerBase(authHelper)
{
  [Authorize, HttpPut("{userId}")]
  public async Task<ActionResult> Register(string userId, [FromBody] RegisterDeviceReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => service.Register(userId, new DeviceRecord { Token = req.Token, Platform = req.Platform }))
      .Then(_ => new Unit(), Errors.MapNone);
    return this.ReturnUnitResult(result);
  }

  [Authorize, HttpDelete("{userId}")]
  public async Task<ActionResult> Unregister(string userId, [FromQuery] string token)
  {
    var result = await this.GuardAsync(userId).ThenAwait(_ => service.Unregister(userId, token));
    return this.ReturnUnitNullableResult(result,
      new EntityNotFound("Device Not Found", typeof(DevicePrincipal), "token"));
  }
}
