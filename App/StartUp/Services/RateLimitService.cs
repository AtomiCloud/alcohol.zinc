using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace App.StartUp.Services;

// Rate limits for routes anyone can call without signing in.
public static class RateLimitService
{
  public const string PublicLink = "public-link";
  public const int PublicLinkPerMinute = 30;

  public static IServiceCollection AddRateLimitService(this IServiceCollection services) =>
    services.AddRateLimiter(o =>
    {
      o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
      o.OnRejected = (ctx, _) =>
      {
        if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var after))
          ctx.HttpContext.Response.Headers.RetryAfter =
            ((int)Math.Ceiling(after.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
      };
      o.AddPolicy(PublicLink, ctx => RateLimitPartition.GetFixedWindowLimiter(ClientKey(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
          PermitLimit = PublicLinkPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
        }));
    });

  // The caller's address as the edge saw it: Cloudflare's header, else the address the ingress
  // appended last to X-Forwarded-For (earlier entries are whatever the client sent), else the socket.
  public static string ClientKey(HttpContext ctx)
  {
    var cf = ctx.Request.Headers["CF-Connecting-IP"].ToString();
    if (!string.IsNullOrWhiteSpace(cf)) return cf.Trim();
    var xff = ctx.Request.Headers["X-Forwarded-For"].ToString();
    if (!string.IsNullOrWhiteSpace(xff)) return xff.Split(',')[^1].Trim();
    return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
  }
}
