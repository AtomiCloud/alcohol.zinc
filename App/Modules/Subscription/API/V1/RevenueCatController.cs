using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using App.Modules.Common;
using App.StartUp.Options;
using App.StartUp.Services.Auth;
using Asp.Versioning;
using Domain.Subscription;
using Domain.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace App.Modules.Subscription.API.V1;

// RevenueCat's webhook for Apple and Google subscriptions. Every event only triggers a re-read of the
// user's store plan from RevenueCat's REST API, so a repeated, late or out-of-order event can't
// leave a wrong state. A 5xx makes RevenueCat retry the delivery.
[ApiVersion(1.0)]
[ApiController]
[Route("api/v{version:apiVersion}/[controller]")]
public class RevenueCatController(
  IAuthHelper authHelper,
  IOptionsMonitor<RevenueCatOption> options,
  IStoreEventRepository deliveries,
  IStoreBillingService storeBilling,
  IUserService users,
  ILogger<RevenueCatController> logger
) : AtomiControllerBase(authHelper)
{
  [AllowAnonymous, HttpPost("webhook")]
  public async Task<ActionResult> Webhook([FromBody] JsonElement body)
  {
    var opt = options.CurrentValue;
    if (!opt.WebhookConfigured) return this.NotFound();
    if (!Authorized(this.Request.Headers.Authorization.ToString(), opt.WebhookAuthorization))
      return this.Unauthorized();

    var e = RevenueCatWebhookParser.Parse(body);
    if (e == null)
    {
      logger.LogWarning("Ignoring an unreadable RevenueCat webhook event");
      return this.Ok();
    }

    var begin = await deliveries.Begin(e.Id, e.Hint.Type, e.AppUserId);
    if (!begin.IsSuccess()) return this.StatusCode(500);
    if (!begin.Get()) return this.Ok(); // already processed

    foreach (var userId in e.UserIds)
    {
      var user = await users.GetById(userId);
      if (!user.IsSuccess()) return this.StatusCode(500);
      if (user.Get() == null)
      {
        logger.LogWarning("RevenueCat event {EventId} ({Type}) names no LazyTax user; skipped", e.Id, e.Hint.Type);
        continue;
      }

      var synced = await storeBilling.Sync(userId, e.Hint);
      if (!synced.IsSuccess())
      {
        logger.LogError(synced.FailureOrDefault(), "RevenueCat event {EventId} ({Type}) sync failed for {UserId}",
          e.Id, e.Hint.Type, userId);
        return this.StatusCode(500);
      }
    }

    var done = await deliveries.Done(e.Id);
    return done.IsSuccess() ? this.Ok() : this.StatusCode(500);
  }

  // RevenueCat sends the configured value as the Authorization header; "Bearer <value>" also works.
  public static bool Authorized(string header, string expected)
  {
    var value = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : header;
    return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(expected));
  }
}

public record RevenueCatWebhookEvent(string Id, string AppUserId, List<string> UserIds, StoreEventHint Hint);

public static class RevenueCatWebhookParser
{
  // Null for a malformed body. UserIds lists the LazyTax users the event touches: the app user, and
  // both sides of a transfer. RevenueCat anonymous ids are never LazyTax users.
  public static RevenueCatWebhookEvent? Parse(JsonElement body)
  {
    if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("event", out var ev)
                                               || ev.ValueKind != JsonValueKind.Object)
      return null;
    var id = Str(ev, "id");
    var type = Str(ev, "type");
    if (id == null || type == null || !ev.TryGetProperty("event_timestamp_ms", out var ts)
        || !ts.TryGetInt64(out var ms) || ms < 0 || ms > 253402300799999)
      return null;

    var appUserId = Str(ev, "app_user_id") ?? string.Empty;
    var ids = new List<string> { appUserId };
    if (type == "TRANSFER")
      ids.AddRange(Strs(ev, "transferred_from").Concat(Strs(ev, "transferred_to")));

    return new RevenueCatWebhookEvent(id, appUserId,
      ids.Where(u => !string.IsNullOrWhiteSpace(u) && !u.StartsWith("$RCAnonymousID", StringComparison.Ordinal))
        .Distinct().ToList(),
      new StoreEventHint
      {
        Type = type,
        OccurredAt = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime,
        NewProductId = Str(ev, "new_product_id"),
        CancelReason = Str(ev, "cancel_reason"),
        ExpirationReason = Str(ev, "expiration_reason"),
        OriginalTransactionId = Str(ev, "original_transaction_id")
      });
  }

  private static string? Str(JsonElement o, string name) =>
    o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

  private static IEnumerable<string> Strs(JsonElement o, string name) =>
    o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
      ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)
      : [];
}
