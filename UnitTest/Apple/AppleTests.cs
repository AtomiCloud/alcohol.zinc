using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using App.Modules.Apple;
using App.StartUp.Options;
using App.StartUp.Registry;
using CSharp_Result;
using Domain.Apple;
using Domain.User;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UnitTest.User;

namespace UnitTest.Apple;

// AppleService + the real AppleApi over a fake Apple HTTP server.
public class AppleTests
{
  private const string ClientId = "cloud.durian.pichu.alcohol.neon.app";
  private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

  private static AppleOption Option(bool enabled = true) => new()
  {
    Enabled = enabled,
    TeamId = "TEAM123456",
    KeyId = "KEY1234567",
    ClientId = ClientId,
    // As stored in a secret: line breaks written as \n.
    PrivateKey = Key.ExportPkcs8PrivateKeyPem().Replace("\n", "\\n"),
  };

  private sealed class Fixture
  {
    public readonly FakeApple Http = new();
    public readonly FakeTokens Tokens = new();
    public readonly FakeQueue Queue = new();
    public readonly AppleService Service;

    public Fixture(AppleOption? option = null)
    {
      var api = new AppleApi(new Factory(this.Http), new Monitor(option ?? Option()), NullLogger<AppleApi>.Instance);
      this.Service = new AppleService(api, this.Tokens, this.Queue, NullLogger<AppleService>.Instance);
    }
  }

  [Fact]
  public async Task Link_SwapsTheCodeWithASignedClientSecret_AndStoresTheRefreshToken()
  {
    var f = new Fixture();
    f.Http.Respond(HttpStatusCode.OK, """{"access_token":"a","refresh_token":"r-1","id_token":"x","expires_in":3600}""");

    var result = await f.Service.Link("u1", "code-1");

    result.IsSuccess().Should().BeTrue();
    f.Tokens.Rows["u1"].RefreshToken.Should().Be("r-1");

    var call = f.Http.Calls.Should().ContainSingle().Subject;
    call.Path.Should().Be("/auth/token");
    call.Form["grant_type"].Should().Be("authorization_code");
    call.Form["code"].Should().Be("code-1");
    call.Form["client_id"].Should().Be(ClientId);

    // client_secret: ES256 JWT that verifies with the key's public half and carries Apple's claims.
    var parts = call.Form["client_secret"].Split('.');
    parts.Should().HaveCount(3);
    Key.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), FromBase64Url(parts[2]),
      HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation).Should().BeTrue();
    var header = JsonDocument.Parse(FromBase64Url(parts[0])).RootElement;
    header.GetProperty("alg").GetString().Should().Be("ES256");
    header.GetProperty("kid").GetString().Should().Be("KEY1234567");
    var claims = JsonDocument.Parse(FromBase64Url(parts[1])).RootElement;
    claims.GetProperty("iss").GetString().Should().Be("TEAM123456");
    claims.GetProperty("sub").GetString().Should().Be(ClientId);
    claims.GetProperty("aud").GetString().Should().Be("https://appleid.apple.com");
    var iat = claims.GetProperty("iat").GetInt64();
    var exp = claims.GetProperty("exp").GetInt64();
    (exp - iat).Should().BeInRange(1, 180L * 24 * 3600);
  }

  [Fact]
  public async Task Link_SameCodeAgain_IsANoOp_ButANewCodeReplacesTheToken()
  {
    var f = new Fixture();
    f.Http.Respond(HttpStatusCode.OK, """{"refresh_token":"r-1"}""");
    f.Http.Respond(HttpStatusCode.OK, """{"refresh_token":"r-2"}""");

    (await f.Service.Link("u1", "code-1")).IsSuccess().Should().BeTrue();
    (await f.Service.Link("u1", "code-1")).IsSuccess().Should().BeTrue("the app may retry the same code");
    f.Http.Calls.Should().HaveCount(1, "a repeated code must not reach Apple (it would be refused as used)");

    (await f.Service.Link("u1", "code-2")).IsSuccess().Should().BeTrue();
    f.Http.Calls.Should().HaveCount(2);
    f.Tokens.Rows["u1"].RefreshToken.Should().Be("r-2");
  }

  [Fact]
  public async Task Link_CodeRejectedByApple_FailsAsRejected_AndStoresNothing()
  {
    var f = new Fixture();
    f.Http.Respond(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");

    var result = await f.Service.Link("u1", "expired");

    result.FailureOrDefault().Should().BeOfType<AppleCodeRejectedException>();
    f.Tokens.Rows.Should().BeEmpty();
  }

  [Fact]
  public async Task Link_OtherAppleError_IsUnavailable_NotRejected()
  {
    // invalid_client is our config, not the user's code: retrying sign-in would not help.
    var f = new Fixture();
    f.Http.Respond(HttpStatusCode.BadRequest, """{"error":"invalid_client"}""");

    var result = await f.Service.Link("u1", "code-1");

    result.FailureOrDefault().Should().BeOfType<AppleUnavailableException>()
      .Which.Reason.Should().Be(AppleUnavailableReason.AppleError);
  }

  [Fact]
  public async Task Link_NotConfigured_IsUnavailable_WithoutCallingApple()
  {
    var noKey = Option();
    noKey.PrivateKey = ""; // the secret exists but is still empty
    var f = new Fixture(noKey);

    var result = await f.Service.Link("u1", "code-1");

    result.FailureOrDefault().Should().BeOfType<AppleUnavailableException>()
      .Which.Reason.Should().Be(AppleUnavailableReason.NotConfigured);
    f.Http.Calls.Should().BeEmpty();
  }

  [Fact]
  public async Task Delete_WithStoredToken_RevokesIt_AndDeletesTheRow()
  {
    var f = new Fixture();
    f.Tokens.Seed("u1", "r-1");
    f.Http.Respond(HttpStatusCode.OK, "");

    var result = await f.Service.RevokeForDeletion("u1", "ignored-code");

    result.IsSuccess().Should().BeTrue();
    var call = f.Http.Calls.Should().ContainSingle("a stored token needs no code swap").Subject;
    call.Path.Should().Be("/auth/revoke");
    call.Form["token"].Should().Be("r-1");
    call.Form["token_type_hint"].Should().Be("refresh_token");
    call.Form["client_id"].Should().Be(ClientId);
    f.Tokens.Rows.Should().BeEmpty();
    f.Queue.Rows.Should().BeEmpty();
  }

  [Theory]
  [InlineData(true)] // network down
  [InlineData(false)] // Apple answers 503
  public async Task Delete_AppleDown_QueuesTheToken_AndTheAccountDeletionStillSucceeds(bool throws)
  {
    var f = new Fixture();
    f.Tokens.Seed("u1", "r-1");
    if (throws) f.Http.Fail(new HttpRequestException("connection refused"));
    else f.Http.Respond(HttpStatusCode.ServiceUnavailable, "");
    var users = new FakeUserRepository();
    var userService = new UserService(users, new FakeStreakRepository(), new ImmediateTransactionManager());

    var deleted = await userService.DeleteAccount("u1", blockOnDebt: true,
      () => f.Service.RevokeForDeletion("u1", null));

    deleted.IsSuccess().Should().BeTrue();
    users.DeleteAllRemnantsCalls.Should().ContainSingle().Which.Should().Be("u1");
    f.Queue.Rows.Values.Should().ContainSingle().Which.Record.RefreshToken.Should().Be("r-1");
    f.Tokens.Rows.Should().BeEmpty("the user's row goes; the queue keeps the token");
  }

  [Fact]
  public async Task Delete_NoStoredToken_WithHeaderCode_SwapsThenRevokes()
  {
    var f = new Fixture();
    f.Http.Respond(HttpStatusCode.OK, """{"refresh_token":"r-fresh"}""");
    f.Http.Respond(HttpStatusCode.OK, "");

    var result = await f.Service.RevokeForDeletion("u1", "fresh-code");

    result.IsSuccess().Should().BeTrue();
    f.Http.Calls.Select(c => c.Path).Should().Equal("/auth/token", "/auth/revoke");
    f.Http.Calls[0].Form["code"].Should().Be("fresh-code");
    f.Http.Calls[1].Form["token"].Should().Be("r-fresh");
    f.Queue.Rows.Should().BeEmpty();
    f.Tokens.Rows.Should().BeEmpty();
  }

  [Fact]
  public async Task Delete_NoStoredToken_NoHeader_DoesNothing()
  {
    var f = new Fixture();

    var result = await f.Service.RevokeForDeletion("u1", null);

    result.IsSuccess().Should().BeTrue();
    f.Http.Calls.Should().BeEmpty();
    f.Queue.Rows.Should().BeEmpty();
  }

  [Fact]
  public async Task Delete_NotConfigured_QueuesTheStoredToken_WithoutCallingApple()
  {
    var f = new Fixture(Option(enabled: false));
    f.Tokens.Seed("u1", "r-1");

    var result = await f.Service.RevokeForDeletion("u1", "code");

    result.IsSuccess().Should().BeTrue();
    f.Http.Calls.Should().BeEmpty();
    f.Queue.Rows.Values.Should().ContainSingle().Which.Record.RefreshToken.Should().Be("r-1");
    f.Tokens.Rows.Should().BeEmpty();
  }

  [Fact]
  public async Task Retry_FailureBacksOff_SuccessAndLastAttemptDeleteTheRow()
  {
    var now = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
    var f = new Fixture();
    var id = f.Queue.Seed("r-1");

    f.Http.Respond(HttpStatusCode.InternalServerError, "");
    await f.Service.RetryRevocation(f.Queue.Claimed(id, attempts: 3), maxAttempts: 5, now);
    f.Queue.Rows[id].Next.Should().Be(now.AddMinutes(8), "attempt 3 waits 2^3 minutes");

    f.Http.Respond(HttpStatusCode.InternalServerError, "");
    await f.Service.RetryRevocation(f.Queue.Claimed(id, attempts: 5), maxAttempts: 5, now);
    f.Queue.Rows.Should().BeEmpty("the last attempt drops the row");

    var id2 = f.Queue.Seed("r-2");
    f.Http.Respond(HttpStatusCode.OK, "");
    await f.Service.RetryRevocation(f.Queue.Claimed(id2, attempts: 1), maxAttempts: 5, now);
    f.Queue.Rows.Should().BeEmpty();
    f.Http.Calls.Last().Form["token"].Should().Be("r-2");
  }

  [Fact]
  public void Backoff_IsCappedAtADay()
  {
    AppleService.Backoff(1).Should().Be(TimeSpan.FromMinutes(2));
    AppleService.Backoff(30).Should().Be(TimeSpan.FromDays(1));
  }

  private static byte[] FromBase64Url(string s)
  {
    var b = s.Replace('-', '+').Replace('_', '/');
    return Convert.FromBase64String(b.PadRight(b.Length + (4 - b.Length % 4) % 4, '='));
  }

  // ---- fakes ----

  public record Call(string Path, Dictionary<string, string> Form);

  private sealed class FakeApple : HttpMessageHandler
  {
    private readonly Queue<Func<HttpResponseMessage>> _responses = new();
    public readonly List<Call> Calls = [];

    public void Respond(HttpStatusCode code, string json) =>
      this._responses.Enqueue(() => new HttpResponseMessage(code)
      {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
      });

    public void Fail(Exception e) => this._responses.Enqueue(() => throw e);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
      var body = await request.Content!.ReadAsStringAsync(ct);
      var form = body.Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => p.Split('=', 2))
        .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]));
      this.Calls.Add(new Call(request.RequestUri!.AbsolutePath, form));
      request.Method.Should().Be(HttpMethod.Post);
      return this._responses.Dequeue()();
    }
  }

  private sealed class Factory(FakeApple handler) : IHttpClientFactory
  {
    public HttpClient CreateClient(string name)
    {
      name.Should().Be(HttpClients.Apple);
      return new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("https://appleid.apple.com") };
    }
  }

  private sealed class Monitor(AppleOption value) : IOptionsMonitor<AppleOption>
  {
    public AppleOption CurrentValue => value;
    public AppleOption Get(string? name) => value;
    public IDisposable? OnChange(Action<AppleOption, string?> listener) => null;
  }

  private sealed class FakeTokens : IAppleTokenRepository
  {
    public readonly Dictionary<string, AppleTokenRecord> Rows = [];

    public void Seed(string userId, string token) =>
      this.Rows[userId] = new AppleTokenRecord { RefreshToken = token, CodeHash = "seeded" };

    public Task<Result<AppleTokenPrincipal?>> Get(string userId) =>
      Task.FromResult<Result<AppleTokenPrincipal?>>(this.Rows.TryGetValue(userId, out var r)
        ? new AppleTokenPrincipal { Id = Guid.Empty, UserId = userId, Record = r }
        : null);

    public Task<Result<AppleTokenPrincipal>> Upsert(string userId, AppleTokenRecord record)
    {
      this.Rows[userId] = record;
      return Task.FromResult<Result<AppleTokenPrincipal>>(
        new AppleTokenPrincipal { Id = Guid.Empty, UserId = userId, Record = record });
    }

    public Task<Result<Unit?>> Delete(string userId) =>
      Task.FromResult<Result<Unit?>>(this.Rows.Remove(userId) ? new Unit() : (Unit?)null);
  }

  private sealed class FakeQueue : IAppleRevocationRepository
  {
    public readonly Dictionary<Guid, (AppleRevocationRecord Record, DateTime Next)> Rows = [];

    public Guid Seed(string token)
    {
      var id = Guid.NewGuid();
      this.Rows[id] = (new AppleRevocationRecord { RefreshToken = token }, DateTime.MinValue);
      return id;
    }

    public AppleRevocationPrincipal Claimed(Guid id, int attempts) =>
      new() { Id = id, Attempts = attempts, Record = this.Rows[id].Record };

    public Task<Result<Unit>> Enqueue(AppleRevocationRecord record)
    {
      this.Rows[Guid.NewGuid()] = (record, DateTime.MinValue);
      return Task.FromResult<Result<Unit>>(new Unit());
    }

    public Task<Result<List<AppleRevocationPrincipal>>> Claim(int batchSize, TimeSpan lease) =>
      throw new NotSupportedException();

    public Task<Result<Unit>> Reschedule(Guid id, DateTime nextAttemptAtUtc)
    {
      this.Rows[id] = (this.Rows[id].Record, nextAttemptAtUtc);
      return Task.FromResult<Result<Unit>>(new Unit());
    }

    public Task<Result<Unit>> Delete(Guid id)
    {
      this.Rows.Remove(id);
      return Task.FromResult<Result<Unit>>(new Unit());
    }
  }
}
