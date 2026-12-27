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
      var access = await AccessToken(o);
      var ttl = (int)message.Ttl.TotalSeconds;
      // Android shows one notification per tag (one per quest) on its channel: "quest" buzzes,
      // "quest_quiet" doesn't. The app creates both channels.
      var androidNotification = new Dictionary<string, object>();
      if (message.ThreadId != null)
      {
        androidNotification["tag"] = message.ThreadId;
        androidNotification["channel_id"] = message.Silent ? "quest_quiet" : "quest";
      }

      if (message.Silent) androidNotification["notification_priority"] = "PRIORITY_LOW";
      var android = new Dictionary<string, object> { ["priority"] = "high", ["ttl"] = $"{ttl}s" };
      if (androidNotification.Count > 0) android["notification"] = androidNotification;
      if (message.CollapseKey != null) android["collapse_key"] = message.CollapseKey;

      var headers = new Dictionary<string, string>
      {
        ["apns-priority"] = "10",
        ["apns-expiration"] = DateTimeOffset.UtcNow.AddSeconds(ttl).ToUnixTimeSeconds().ToString(),
      };
      if (message.CollapseKey != null) headers["apns-collapse-id"] = message.CollapseKey;
      // content-available wakes the app briefly, so it can drop a reminder the push made moot (and
      // refresh the home screen widget).
      var aps = new Dictionary<string, object> { ["content-available"] = 1 };
      if (message.Silent) aps["interruption-level"] = "passive";
      else aps["sound"] = "default";
      if (message.ThreadId != null) aps["thread-id"] = message.ThreadId;
      if (message.Category != null) aps["category"] = message.Category;

      var body = new
      {
        message = new
        {
          token,
          notification = new { title = message.Title, body = message.Body },
          data = message.Data,
          android,
          apns = new { headers, payload = new { aps } }
        }
      };
      using var request = new HttpRequestMessage(HttpMethod.Post, $"v1/projects/{o.ProjectId}/messages:send")
      {
        Content = JsonContent.Create(body)
      };
      request.Headers.Authorization = new("Bearer", access);
      using var response = await Http.SendAsync(request);
      if (response.IsSuccessStatusCode) return PushResult.Sent;

      var error = await ErrorCode(response);
      // A token of an app that was removed, or that Firebase expired: never valid again.
      if (error == "UNREGISTERED") return PushResult.Unregistered;
      if (response.StatusCode == HttpStatusCode.Unauthorized) _token = null;
      return new HttpRequestException($"FCM send returned {(int)response.StatusCode} {error}", null,
        response.StatusCode);
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
                                or CryptographicException or ArgumentException)
    {
      logger.LogError("FCM send failed: {Type} {Message}", e.GetType().Name, e.Message);
      return e;
    }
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

  // FCM's error bodies carry details[].errorCode (e.g. UNREGISTERED); only that is read.
  private static async Task<string?> ErrorCode(HttpResponseMessage response)
  {
    try
    {
      using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
      if (!doc.RootElement.TryGetProperty("error", out var error)) return null;
      if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
        foreach (var d in details.EnumerateArray())
          if (d.TryGetProperty("errorCode", out var code))
            return code.GetString();
      return error.TryGetProperty("status", out var status) ? status.GetString() : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  private static string Base64Url(byte[] bytes) =>
    Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
