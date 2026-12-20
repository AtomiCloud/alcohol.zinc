using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using App.StartUp.Options;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Apple;
using Microsoft.Extensions.Options;

namespace App.Modules.Apple;

// appleid.apple.com/auth: token (code swap) and revoke. See Apple's "Generate and validate tokens",
// "Revoke tokens" and TN3194. Never logs tokens, codes or the client secret.
public class AppleApi(
  IHttpClientFactory factory,
  IOptionsMonitor<AppleOption> options,
  ILogger<AppleApi> logger
) : IAppleApi
{
  private const string Audience = "https://appleid.apple.com";

  // Apple allows up to 6 months; a short-lived secret is cheap to sign and leaks nothing lasting.
  private static readonly TimeSpan SecretLifetime = TimeSpan.FromMinutes(5);

  private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

  private record TokenRes(string? RefreshToken);

  private record ErrorRes(string? Error);

  private HttpClient Http => factory.CreateClient(HttpClients.Apple);

  public bool Enabled => options.CurrentValue.Configured;

  public Task<Result<string?>> ExchangeCode(string authorizationCode) =>
    Send("Token", "auth/token", new Dictionary<string, string>
    {
      ["grant_type"] = "authorization_code",
      ["code"] = authorizationCode,
    }, async response =>
    {
      if (!response.IsSuccessStatusCode)
      {
        var error = await ErrorCode(response);
        if (response.StatusCode != HttpStatusCode.BadRequest || error != "invalid_grant")
          throw Failed(response, "Token", error);
        logger.LogWarning("Apple refused the authorization code (invalid_grant)");
        return (string?)null;
      }

      var token = await response.Content.ReadFromJsonAsync<TokenRes>(Json);
      if (string.IsNullOrEmpty(token?.RefreshToken))
        throw new HttpRequestException("Apple token response has no refresh_token");
      return token.RefreshToken;
    });

  public Task<Result<Unit>> Revoke(string refreshToken) =>
    Send("Revoke", "auth/revoke", new Dictionary<string, string>
    {
      ["token"] = refreshToken,
      ["token_type_hint"] = "refresh_token",
    }, async response =>
    {
      if (!response.IsSuccessStatusCode) throw Failed(response, "Revoke", await ErrorCode(response));
      return new Unit();
    });

  // Network errors, timeouts, bad config and non-2xx answers are failures.
  private async Task<Result<T>> Send<T>(string op, string path, Dictionary<string, string> form,
    Func<HttpResponseMessage, Task<T>> read)
  {
    try
    {
      var o = options.CurrentValue;
      form["client_id"] = o.ClientId;
      form["client_secret"] = ClientSecret(o, DateTimeOffset.UtcNow);
      using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
      using var response = await Http.SendAsync(request);
      return await read(response);
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
                                or CryptographicException or ArgumentException)
    {
      logger.LogError("Apple {Op} failed: {Type} {Message}", op, e.GetType().Name, e.Message);
      return e;
    }
  }

  private static HttpRequestException Failed(HttpResponseMessage response, string op, string? error) =>
    new($"Apple {op} returned {(int)response.StatusCode} {error}", null, response.StatusCode);

  // Apple's error bodies are {"error": "<code>"}; only the code is read.
  private static async Task<string?> ErrorCode(HttpResponseMessage response)
  {
    try
    {
      return (await response.Content.ReadFromJsonAsync<ErrorRes>(Json))?.Error;
    }
    catch (Exception e) when (e is JsonException or NotSupportedException)
    {
      return null;
    }
  }

  // ES256 JWT signed with the Sign in with Apple key: iss team, sub client, aud appleid.apple.com.
  public static string ClientSecret(AppleOption o, DateTimeOffset now)
  {
    var header = new Dictionary<string, string> { ["alg"] = "ES256", ["kid"] = o.KeyId };
    var payload = new Dictionary<string, object>
    {
      ["iss"] = o.TeamId,
      ["iat"] = now.ToUnixTimeSeconds(),
      ["exp"] = now.Add(SecretLifetime).ToUnixTimeSeconds(),
      ["aud"] = Audience,
      ["sub"] = o.ClientId,
    };
    var unsigned = $"{Base64Url(JsonSerializer.SerializeToUtf8Bytes(header))}.{Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload))}";

    using var key = ECDsa.Create();
    // The .p8 text; line breaks may be written as \n.
    key.ImportFromPem(o.PrivateKey.Replace("\\n", "\n").Trim());
    // IEEE P1363 (r || s), the JWS form of ES256.
    var signature = key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256,
      DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    return $"{unsigned}.{Base64Url(signature)}";
  }

  private static string Base64Url(byte[] bytes) =>
    Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
