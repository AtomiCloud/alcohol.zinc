using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using App.StartUp.Options;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Subscription;
using Microsoft.Extensions.Options;

namespace App.Modules.Subscription;

// RevenueCat REST API v1: GET /subscribers/{app_user_id}. The app user id is the LazyTax user id.
// Never logs the key.
public class RevenueCatApi(
  IHttpClientFactory factory,
  IOptionsMonitor<RevenueCatOption> options,
  ILogger<RevenueCatApi> logger
) : IStoreCustomerApi
{
  public bool Enabled => options.CurrentValue.Configured;

  public bool TestStore => options.CurrentValue.TestStore;

  public async Task<Result<StoreCustomer>> Get(string userId, SubscriptionSource testStoreAs)
  {
    if (!this.Enabled) return new StoreUnavailableException();
    try
    {
      using var request = new HttpRequestMessage(HttpMethod.Get, $"subscribers/{Uri.EscapeDataString(userId)}");
      request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.CurrentValue.SecretApiKey);
      using var response = await factory.CreateClient(HttpClients.RevenueCat).SendAsync(request);
      if (!response.IsSuccessStatusCode)
        throw new HttpRequestException($"RevenueCat subscriber returned {(int)response.StatusCode}", null,
          response.StatusCode);
      using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
      return ParseCustomer(doc.RootElement, this.TestStore ? testStoreAs : null);
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
    {
      logger.LogError("RevenueCat subscriber read failed for {UserId}: {Type} {Message}", userId, e.GetType().Name,
        e.Message);
      return e;
    }
  }

  // The v1 Customer Info body. Only App Store and Play Store subscriptions count; promotional and web
  // stores are not LazyTax billing. Test Store ones count as testStoreAs when it is set.
  public static StoreCustomer ParseCustomer(JsonElement root, SubscriptionSource? testStoreAs = null)
  {
    var subscriber = root.GetProperty("subscriber");
    var entitlements = new Dictionary<string, string>();
    if (subscriber.TryGetProperty("entitlements", out var ents) && ents.ValueKind == JsonValueKind.Object)
      foreach (var e in ents.EnumerateObject())
        if (Str(e.Value, "product_identifier") is { } product)
          entitlements[e.Name] = product;

    var subscriptions = new Dictionary<string, StoreSubscription>();
    if (subscriber.TryGetProperty("subscriptions", out var subs) && subs.ValueKind == JsonValueKind.Object)
      foreach (var s in subs.EnumerateObject())
      {
        SubscriptionSource? source = Str(s.Value, "store") switch
        {
          "app_store" => SubscriptionSource.Apple,
          "play_store" => SubscriptionSource.Google,
          "test_store" => testStoreAs,
          _ => null
        };
        if (source == null || Date(s.Value, "purchase_date") is not { } purchased) continue;
        subscriptions[s.Name] = new StoreSubscription
        {
          ProductId = s.Name,
          Source = source.Value,
          PurchasedAt = purchased,
          ExpiresAt = Date(s.Value, "expires_date"),
          GraceEndsAt = Date(s.Value, "grace_period_expires_date"),
          UnsubscribedAt = Date(s.Value, "unsubscribe_detected_at"),
          BillingIssueAt = Date(s.Value, "billing_issues_detected_at"),
          RefundedAt = Date(s.Value, "refunded_at"),
          AutoResumeAt = Date(s.Value, "auto_resume_date"),
          TransactionId = s.Value.TryGetProperty("store_transaction_id", out var t)
            ? t.ValueKind switch
            {
              JsonValueKind.String => t.GetString(),
              JsonValueKind.Number => t.GetRawText(),
              _ => null
            }
            : null
        };
      }

    return new StoreCustomer { Entitlements = entitlements, Subscriptions = subscriptions };
  }

  private static string? Str(JsonElement o, string name) =>
    o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

  private static DateTime? Date(JsonElement o, string name) =>
    Str(o, name) is { } s && DateTime.TryParse(s, CultureInfo.InvariantCulture,
      DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
      ? d
      : null;
}

// How long reservations and pending store payments block, from RevenueCatOption.
public class StoreBillingPolicy(IOptionsMonitor<RevenueCatOption> options) : IStoreBillingPolicy
{
  public TimeSpan Reservation => TimeSpan.FromMinutes(options.CurrentValue.ReservationMinutes);

  public TimeSpan PendingWait(SubscriptionSource source) => TimeSpan.FromHours(source == SubscriptionSource.Apple
    ? options.CurrentValue.ApplePendingHours
    : options.CurrentValue.GooglePendingHours);
}
