using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using App.StartUp.Options;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Device;
using Microsoft.Extensions.Options;

namespace App.Modules.Device;

// Firebase Cloud Messaging HTTP v1 (firebase.google.com/docs/cloud-messaging/send-message), signed in
// with the service account through Google's OAuth JWT flow. Never logs tokens or the key.
public class FcmPushSender(
  IHttpClientFactory factory,
  IOptionsMonitor<FirebaseOption> options,
  ILogger<FcmPushSender> logger
) : IPushSender
{
  private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

  // One access token (an hour long) for every scope of this process.
  private static readonly SemaphoreSlim TokenGate = new(1, 1);
  private static (string Email, string Token, DateTimeOffset ExpiresAt)? _token;

  private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

  private record ServiceAccount(string ClientEmail, string PrivateKey, string TokenUri);

  private record TokenRes(string AccessToken, int ExpiresIn);

  private HttpClient Http => factory.CreateClient(HttpClients.Fcm);

  public bool Enabled => options.CurrentValue.Configured;

  public async Task<Result<PushResult>> Send(string token, PushMessage message)
  {
    try
    {
      var o = options.CurrentValue;
      string access;
      try
      {
        access = await AccessToken(o);
      }
      catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
      {
        // Google OAuth down or unreachable: nothing went to FCM yet, so try again later.
        logger.LogWarning("Google OAuth did not answer: {Type} {Message}", e.GetType().Name, e.Message);
        return PushResult.Retry();
      }

      using var request = new HttpRequestMessage(HttpMethod.Post, $"v1/projects/{o.ProjectId}/messages:send")
      {
        Content = JsonContent.Create(Body(token, message, DateTimeOffset.UtcNow))
      };
      request.Headers.Authorization = new("Bearer", access);
      using var response = await Http.SendAsync(request);
      if (response.IsSuccessStatusCode) return PushResult.Sent;

      var error = await ReadError(response);
      var result = Classify(response.StatusCode, error, RetryAfter(response));
      if (result is { Outcome: PushOutcome.Retry } && response.StatusCode == HttpStatusCode.Unauthorized)
        _token = null; // our access token expired early: sign in again next time
      if (result != null) return result;
      return new HttpRequestException($"FCM send returned {(int)response.StatusCode} {error.Code}", null,
        response.StatusCode);
    }
    catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.NameResolutionError
                                           or HttpRequestError.ConnectionError)
    {
      // The request never left: try again later.
      logger.LogWarning("FCM unreachable: {Message}", e.Message);
      return PushResult.Retry();
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
                                or CryptographicException or ArgumentException or InvalidOperationException)
    {
      // A timeout or a dropped answer may still have reached the phone, so it is not sent again: a
      // second sound would break the buzz limit. Also our key or message being wrong: logged.
      logger.LogError("FCM send failed: {Type} {Message}", e.GetType().Name, e.Message);
      return e;
    }
  }

  // The FCM v1 send body for one token.
  public static Dictionary<string, object> Body(string token, PushMessage message, DateTimeOffset now)
  {
    var ttl = (int)message.Ttl.TotalSeconds;
    var expiration = now.AddSeconds(ttl).ToUnixTimeSeconds().ToString();
    Dictionary<string, object> android, apns;
    if (message.DataOnly)
    {
      // Nothing to show: Android hands Data to the app (normal priority, as Android may demote a
      // high one that shows nothing). iOS wakes the app with a background push, which Apple requires
      // to be push type "background", priority 5, and aps holding only content-available
      // (developer.apple.com/documentation/usernotifications/pushing-background-updates-to-your-app).
      android = new Dictionary<string, object> { ["priority"] = "normal", ["ttl"] = $"{ttl}s" };
      if (message.CollapseKey != null) android["collapse_key"] = message.CollapseKey;
      apns = new Dictionary<string, object>
      {
        ["headers"] = new Dictionary<string, string>
        {
          ["apns-push-type"] = "background",
          ["apns-priority"] = "5",
          ["apns-expiration"] = expiration,
        },
        ["payload"] = new Dictionary<string, object>
          { ["aps"] = new Dictionary<string, object> { ["content-available"] = 1 } },
      };
      return new Dictionary<string, object>
      {
        ["message"] = new Dictionary<string, object>
          { ["token"] = token, ["data"] = message.Data, ["android"] = android, ["apns"] = apns },
      };
    }

    // Android shows one notification per tag (one per quest) on its channel: "quest" buzzes,
    // "quest_quiet" doesn't. The app creates both channels.
    var androidNotification = new Dictionary<string, object>();
    if (message.ThreadId != null)
    {
      androidNotification["tag"] = message.ThreadId;
      androidNotification["channel_id"] = message.Silent ? "quest_quiet" : "quest";
    }

    if (message.Silent) androidNotification["notification_priority"] = "PRIORITY_LOW";
    android = new Dictionary<string, object> { ["priority"] = "high", ["ttl"] = $"{ttl}s" };
    if (androidNotification.Count > 0) android["notification"] = androidNotification;
    if (message.CollapseKey != null) android["collapse_key"] = message.CollapseKey;

    var headers = new Dictionary<string, string>
    {
      ["apns-priority"] = "10",
      ["apns-expiration"] = expiration,
    };
    if (message.CollapseKey != null) headers["apns-collapse-id"] = message.CollapseKey;
    // content-available wakes the app briefly, so it can drop a reminder the push made moot (and
    // refresh the home screen widget).
    var aps = new Dictionary<string, object> { ["content-available"] = 1 };
    if (message.Silent) aps["interruption-level"] = "passive";
    else aps["sound"] = "default";
    if (message.ThreadId != null) aps["thread-id"] = message.ThreadId;
    if (message.Category != null) aps["category"] = message.Category;
    apns = new Dictionary<string, object>
    {
      ["headers"] = headers,
      ["payload"] = new Dictionary<string, object> { ["aps"] = aps },
    };
    return new Dictionary<string, object>
    {
      ["message"] = new Dictionary<string, object>
      {
        ["token"] = token,
        ["notification"] = new Dictionary<string, string> { ["title"] = message.Title, ["body"] = message.Body },
        ["data"] = message.Data,
        ["android"] = android,
        ["apns"] = apns,
      },
    };
  }

  // FCM's error codes (firebase.google.com/docs/reference/fcm/rest/v1/ErrorCode) sorted by what to do
  // with the token. null: neither the token nor the moment is at fault (our message or our setup,
  // e.g. THIRD_PARTY_AUTH_ERROR for a bad APNs key): fail, so it is logged and looked at.
  public static PushResult? Classify(HttpStatusCode status, FcmError error, TimeSpan? retryAfter)
  {
    return error.Code switch
    {
      // Removed app or expired token: never valid again.
      "UNREGISTERED" => PushResult.Dead,
      // A token of another Firebase project. Fail rather than drop: with another landscape's Firebase
      // settings every token would answer this, and dropping would cost everyone their pushes.
      "SENDER_ID_MISMATCH" => null,
      // INVALID_ARGUMENT names the field. Only a bad token is the token's fault; a bad payload field
      // (message.data, message.android.TTL, ...) is ours, and must not cost anyone their pushes.
      "INVALID_ARGUMENT" => error.Fields.Contains("message.token") ? PushResult.Dead : null,
      "QUOTA_EXCEEDED" or "UNAVAILABLE" or "INTERNAL" => PushResult.Retry(retryAfter),
      "THIRD_PARTY_AUTH_ERROR" => null,
      _ => status switch
      {
        HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
          or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout =>
          PushResult.Retry(retryAfter),
        _ => null,
      },
    };
  }

  private static TimeSpan? RetryAfter(HttpResponseMessage response)
  {
    var h = response.Headers.RetryAfter;
    if (h?.Delta is { } delta) return delta;
    if (h?.Date is { } date) return date - DateTimeOffset.UtcNow;
    return null;
  }

  private async Task<string> AccessToken(FirebaseOption o)
  {
    var sa = JsonSerializer.Deserialize<ServiceAccount>(o.ServiceAccountJson, Json)
             ?? throw new JsonException("Firebase service account is empty");
    var now = DateTimeOffset.UtcNow;
    if (_token is { } t && t.Email == sa.ClientEmail && t.ExpiresAt > now.AddMinutes(5)) return t.Token;

    await TokenGate.WaitAsync();
    try
    {
      if (_token is { } again && again.Email == sa.ClientEmail && again.ExpiresAt > now.AddMinutes(5))
        return again.Token;
      using var response = await Http.PostAsync(sa.TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
      {
        ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
        ["assertion"] = Assertion(sa, now),
      }));
      // 4xx but 429: Google refuses our key (revoked, deleted, clock skew), which retrying won't fix.
      if ((int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.TooManyRequests)
        throw new InvalidOperationException($"Google OAuth refused the Firebase key: {(int)response.StatusCode}");
      if (!response.IsSuccessStatusCode)
        throw new HttpRequestException($"Google OAuth returned {(int)response.StatusCode}", null, response.StatusCode);
      var res = await response.Content.ReadFromJsonAsync<TokenRes>(Json)
                ?? throw new JsonException("Google OAuth answer is empty");
      _token = (sa.ClientEmail, res.AccessToken, now.AddSeconds(res.ExpiresIn));
      return res.AccessToken;
    }
    finally
    {
      TokenGate.Release();
    }
  }

  // RS256 JWT for Google's OAuth: iss and sub the service account, aud its token URI.
  private static string Assertion(ServiceAccount sa, DateTimeOffset now)
  {
    var header = new Dictionary<string, string> { ["alg"] = "RS256", ["typ"] = "JWT" };
    var payload = new Dictionary<string, object>
    {
      ["iss"] = sa.ClientEmail,
      ["sub"] = sa.ClientEmail,
      ["aud"] = sa.TokenUri,
      ["scope"] = Scope,
      ["iat"] = now.ToUnixTimeSeconds(),
      ["exp"] = now.AddHours(1).ToUnixTimeSeconds(),
    };
    var unsigned = $"{Base64Url(JsonSerializer.SerializeToUtf8Bytes(header))}.{Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload))}";
    using var key = RSA.Create();
    key.ImportFromPem(sa.PrivateKey);
    var signature = key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    return $"{unsigned}.{Base64Url(signature)}";
  }

  // An FCM error: details[].errorCode (e.g. UNREGISTERED), else the status, and the fields
  // details[].fieldViolations[].field names (e.g. message.token).
  public record FcmError(string? Code, IReadOnlyCollection<string> Fields);

  public static FcmError ParseError(string body)
  {
    try
    {
      using var doc = JsonDocument.Parse(body);
      if (!doc.RootElement.TryGetProperty("error", out var error)) return new FcmError(null, []);
      string? code = null;
      var fields = new List<string>();
      if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
        foreach (var d in details.EnumerateArray())
        {
          if (code == null && d.TryGetProperty("errorCode", out var c)) code = c.GetString();
          if (d.TryGetProperty("fieldViolations", out var violations) && violations.ValueKind == JsonValueKind.Array)
            foreach (var v in violations.EnumerateArray())
              if (v.TryGetProperty("field", out var f) && f.GetString() is { } field)
                fields.Add(field);
        }

      if (code == null && error.TryGetProperty("status", out var status)) code = status.GetString();
      return new FcmError(code, fields);
    }
    catch (JsonException)
    {
      return new FcmError(null, []);
    }
  }

  private static async Task<FcmError> ReadError(HttpResponseMessage response) =>
    ParseError(await response.Content.ReadAsStringAsync());

  private static string Base64Url(byte[] bytes) =>
    Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
