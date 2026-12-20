using System.Net.Mime;
using App.Error;
using App.Error.V1;
using App.Modules.Common;
using App.StartUp.Options;
using App.StartUp.Registry;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Apple;
using Domain.Notification;
using Domain.Payment;
using Domain.Strava;
using Domain.User;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace App.Modules.Users.API.V1;

[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class UserController(
  IUserService service,
  IAuthManagement authManagement,
  CreateUserReqValidator createUserReqValidator,
  UpdateUserReqValidator updateUserReqValidator,
  UserSearchQueryValidator userSearchQueryValidator,
  LinkAppleReqValidator linkAppleReqValidator,
  ITokenDataExtractor tokenDataExtractor,
  IOptions<AppOption> appOption,
  IPaymentService paymentService,
  IStravaService stravaService,
  IAppleService appleService,
  IEmailNotifier notifier,
  IAuthHelper h
) : AtomiControllerBase(h)
{
  [Authorize(Policy = AuthPolicies.OnlyAdmin), HttpGet]
  public async Task<ActionResult<IEnumerable<UserPrincipalRes>>> Search([FromQuery] SearchUserQuery query)
  {
    var x = await userSearchQueryValidator
      .ValidateAsyncResult(query, "Invalid SearchUserQuery")
      .ThenAwait(q => service.Search(q.ToDomain()))
      .Then(x => x.Select(u => u.ToRes()).ToResult());
    return this.ReturnResult(x);
  }

  [Authorize, HttpGet("Me")]
  [Produces("text/plain")]
  public string Me()
  {
    return this.Sub() ?? "none";
  }

  [Authorize, HttpGet("Me/All")]
  public async Task<ActionResult<UserRes>> MeAll()
  {
    var sub = this.Sub();

    Result<UserRes?> nr = (UserRes?)null;

    if (sub == null) this.ReturnNullableResult(nr, new EntityNotFound("User Not Found", typeof(User), sub ?? "none"));

    var user = await this.GuardAsync(sub)
      .ThenAwait(_ => service.GetById(sub!))
      .Then(x => x?.ToRes(), Errors.MapAll);

    return this.ReturnNullableResult(user, new EntityNotFound(
      "User Not Found", typeof(User), sub ?? "none"));
  }

  [Authorize, HttpGet("{id}")]
  public async Task<ActionResult<UserRes>> GetById(string id)
  {
    var user = await this.GuardOrAnyAsync(id, AuthRoles.Field, AuthRoles.Admin)
      .ThenAwait(_ => service.GetById(id))
      .Then(x => x?.ToRes(), Errors.MapAll);

    return this.ReturnNullableResult(user, new EntityNotFound(
      "User Not Found", typeof(User), id));
  }

  [Authorize, HttpGet("username/{username}")]
  public async Task<ActionResult<UserRes>> GetByUsername(string username)
  {
    var user = await service.GetByUsername(username)
      .Then(x => x?.ToRes(), Errors.MapAll)
      .Then(x => this.GuardOrAll(x?.Principal?.Id ?? "", AuthRoles.Field, AuthRoles.Admin)
        .Then(_ => x, Errors.MapAll)
      );
    return this.ReturnNullableResult(user, new EntityNotFound(
      "User Not Found", typeof(User), username));
  }

  [Authorize, HttpPost]
  public async Task<ActionResult<UserPrincipalRes>> Create([FromBody] CreateUserReq req)
  {
    var id = this.Sub();
    if (id == null)
    {
      Result<UserPrincipalRes> x = new Unauthenticated(
        "You are not authenticated"
      ).ToException();
      return this.ReturnResult(x);
    }

    var created = await createUserReqValidator
      .ValidateAsyncResult(req, "Invalid CreateUserReq")
      .ThenAwait(x => tokenDataExtractor.ExtractFromToken(x.IdToken, x.AccessToken))
      .Then<UserToken, UserToken>(x => x.Sub == id
        ? x
        : new DomainProblemException(new InvalidUserToken("Sub of tokens do not match auth token", "ID/Access", []))
      )
      .ThenAwait(x =>
        service.Create(id, x.ToRecord(), () => authManagement.SetClaim(id, LogtoClaims.ZincUpdated, "true")));

    // Welcome email fires only after the create transaction has committed;
    // duplicate Creates fail on the PK conflict, so this sends at most once.
    if (created.IsSuccess())
    {
      var principal = created.Get();
      await notifier.NotifyWelcome(principal.Id, principal.Record.Email, principal.Record.Username);
    }

    var user = created.Then(x => x.ToRes(), Errors.MapAll);
    return this.ReturnResult(user);
  }

  [Authorize, HttpPut("{id}")]
  public async Task<ActionResult<UserPrincipalRes>> Update(string id, [FromBody] UpdateUserReq req)
  {
    var user = await this.GuardAsync(id)
      .ThenAwait(_ => updateUserReqValidator.ValidateAsyncResult(req, "Invalid UpdateUserReq"))
      .ThenAwait(x => tokenDataExtractor.ExtractFromToken(x.IdToken, x.AccessToken))
      .Then<UserToken, UserToken>(x => x.Sub == id
        ? x
        : new DomainProblemException(new InvalidUserToken("Sub of tokens do not match auth token", "ID/Access", []))
      )
      .ThenAwait(x => service.Update(id, x.ToRecord(), null))
      .Then(x => (x?.ToRes()).ToResult());

    return this.ReturnNullableResult(user, new EntityNotFound(
      "User Not Found", typeof(UserPrincipal), id));
  }

  // Called after every native Apple sign-in: swaps the code at Apple and keeps the refresh token
  // (encrypted) to revoke it on account deletion. The same code again is a cheap no-op (204).
  [Authorize, HttpPut("Me/Apple")]
  public async Task<ActionResult> LinkApple([FromBody] LinkAppleReq req)
  {
    var sub = this.Sub();
    var result = await this.GuardAsync(sub)
      .ThenAwait(_ => linkAppleReqValidator.ValidateAsyncResult(req, "Invalid LinkAppleReq"))
      .ThenAwait(x => appleService.Link(sub!, x.AuthorizationCode));
    return this.ReturnUnitResult(result);
  }

  // Lets the app decide, before deletion, whether to ask Apple for a fresh code.
  [Authorize, HttpGet("Me/Apple")]
  public async Task<ActionResult<AppleLinkRes>> GetApple()
  {
    var sub = this.Sub();
    var result = await this.GuardAsync(sub)
      .ThenAwait(_ => appleService.HasToken(sub!))
      .Then(x => new AppleLinkRes(x), Errors.MapAll);
    return this.ReturnResult(result);
  }

  [Authorize, HttpDelete("Me")]
  public async Task<ActionResult> DeleteMe(
    // Optional fresh Apple code, for when Zinc holds no Apple token for this user.
    [FromHeader(Name = "X-Apple-Authorization-Code")] string? appleAuthorizationCode = null)
  {
    // Self-service account deletion: the user id is taken from the token (Sub), never a route
    // param, so a caller can only ever delete THEIR OWN account.
    var sub = this.Sub();

    // DB-first, then Logto (safe partial-failure ordering):
    //  1. DeleteAccount enforces the debt gate BEFORE any destructive write, then hard-deletes all
    //     personal data + anonymize-retains the donation ledger in one transaction. It is idempotent
    //     (a missing user is treated as success), so a retry after a partial failure re-runs cleanly.
    //  2. Only after the DB side commits do we purge the Logto identity (DeleteUser treats 404 as
    //     success). If Logto fails, the request errors but the next retry no-ops the DB and finishes
    //     the Logto purge — no orphaned, unrecoverable PII.
    var result = await this.GuardAsync(sub)
      .ThenAwait(_ => service.DeleteAccount(sub!, appOption.Value.BlockAccountDeletionOnDebt, async () =>
      {
        // Best-effort: revoke ALL stored Airwallex payment consents/mandates (penalty +
        // subscription) before the payment row is purged (runs only after the debt gate
        // passes). A missing consent (most users) or a provider error must NOT block
        // deletion. The call can THROW on transient failures (e.g. an Airwallex timeout
        // the gateway rethrows), so we swallow it here — the gateway already logs the
        // error — and always resolve to success.
        try { await paymentService.DisableAllPaymentConsentsAsync(sub!); }
        catch { /* best-effort — failure already logged downstream; never block deletion */ }
        // Best-effort: revoke LazyTax in Strava (Strava's terms). The purge's cascade deletes the
        // connection either way; a Strava outage must not block deletion.
        try { await stravaService.Disconnect(sub!); }
        catch { /* best-effort — never block deletion */ }
        // Best-effort: revoke Sign in with Apple (App Store 5.1.1(v)). A failed revoke goes to the
        // retry queue inside the service; nothing here may block deletion.
        try { await appleService.RevokeForDeletion(sub!, appleAuthorizationCode); }
        catch { /* best-effort — never block deletion */ }
        return new Unit();
      }))
      .Then(_ => new Unit(), Errors.MapAll)
      .DoAwait(DoType.MapErrors, _ => authManagement.DeleteUser(sub!));

    return this.ReturnUnitResult(result);
  }

  [Authorize(Policy = AuthPolicies.OnlyAdmin), HttpDelete("{id}")]
  public async Task<ActionResult> Delete(string id)
  {
    // DB-first, then Logto (mirrors DeleteMe's safe ordering): never leave DB PII orphaned behind a
    // deleted Logto identity. Delete all DB remnants first; then clean up the Logto identity
    // (best-effort — DeleteUser treats 404 as success and we don't fail the op on it). We attempt the
    // Logto purge even when the DB row was already gone, so an orphaned Logto identity (DB deleted but
    // Logto not) is still cleaned up by this endpoint.
    var dbResult = await service.DeleteAllRemnants(id);
    if (dbResult.IsSuccess())
    {
      // Best-effort Apple revoke (failures go to the retry queue); never blocks the delete.
      try { await appleService.RevokeForDeletion(id, null); }
      catch { /* best-effort */ }
      await authManagement.DeleteUser(id);
    }

    return this.ReturnUnitNullableResult(dbResult, new EntityNotFound(
      "User Not Found", typeof(UserPrincipal), id));
  }
}
