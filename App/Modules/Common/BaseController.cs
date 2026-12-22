using System.Net;
using App.Error;
using App.Error.Common;
using App.Error.V1;
using App.StartUp.Registry;
using App.StartUp.Services.Auth;
using App.Utility;
using CSharp_Result;
using Domain.Exceptions;
using Domain.Friend;
using Domain.Proof;
using Domain.Subscription;
using Microsoft.AspNetCore.Mvc;

namespace App.Modules.Common;

public class AtomiControllerBase(IAuthHelper h) : ControllerBase
{
  protected ActionResult<T> Error<T>(HttpStatusCode code, IDomainProblem problem)
  {
    this.HttpContext.Items[Constants.ProblemContextKey] = problem;
    return this.StatusCode((int)code);
  }

  protected ActionResult Error(HttpStatusCode code, IDomainProblem problem)
  {
    this.HttpContext.Items[Constants.ProblemContextKey] = problem;
    return this.StatusCode((int)code);
  }


  // Error Mapping happens here
  private ActionResult MapException(Exception e)
  {
    return e switch
    {
      DomainProblemException d => d.Problem switch
      {
        EntityNotFound => this.Error(HttpStatusCode.NotFound, d.Problem),
        UnknownFileType unknownFileType => this.Error(HttpStatusCode.NotAcceptable, unknownFileType),
        ValidationError validationError => this.Error(HttpStatusCode.BadRequest, validationError),
        Unauthorized unauthorizedError => this.Error(HttpStatusCode.Forbidden, unauthorizedError),
        Unauthenticated unauthenticatedError => this.Error(HttpStatusCode.Unauthorized, unauthenticatedError),
        EntityConflict entityConflict => this.Error(HttpStatusCode.Conflict, entityConflict),
        MultipleEntityNotFound multipleEntityNotFound => this.Error(HttpStatusCode.NotFound, multipleEntityNotFound),
        _ => this.Error(HttpStatusCode.BadRequest, d.Problem),
      },
      NotFoundException nfe => this.Error(HttpStatusCode.NotFound,
        new EntityNotFound(nfe.Message, nfe.Type, nfe.RequestIdentifier)),
      InvalidProofBindingException ipb => this.Error(HttpStatusCode.BadRequest,
        new ValidationError(ipb.Message, ipb.Errors)),
      InvalidRequestException ire => this.Error(HttpStatusCode.BadRequest,
        new ValidationError(ire.Message, ire.Errors)),
      AccountDeletionBlockedException adb => this.Error(HttpStatusCode.Conflict,
        new AccountDeletionBlocked(adb.TotalDebt, adb.Currency)),
      NoPaymentConsentException npc => this.Error(HttpStatusCode.PreconditionFailed,
        new NoPaymentConsent(npc.UserId)),
      AlreadySubscribedException asub => this.Error(HttpStatusCode.Conflict,
        new AlreadySubscribed(asub.CurrentTier, asub.RequestedTier)),
      InvalidSubscriptionTierException ist => this.Error(HttpStatusCode.BadRequest,
        new InvalidSubscriptionTier(ist.Tier)),
      SubscriptionChargeFailedException scf => this.Error(HttpStatusCode.PaymentRequired,
        new SubscriptionChargeFailed(scf.IntentStatus)),
      NoActiveSubscriptionException nas => this.Error(HttpStatusCode.NotFound,
        new NoActiveSubscription(nas.UserId)),
      SubscriptionBusyException sbe => this.Error(HttpStatusCode.Conflict,
        new RenewalInProgress(sbe.UserId)),
      SubscriptionSourceConflictException ssc => this.Error(HttpStatusCode.Conflict,
        new BillingSourceConflict(ssc.Holder.ToString().ToLowerInvariant(), ssc.Requested.ToString().ToLowerInvariant())),
      StoreUnavailableException => this.Error(HttpStatusCode.ServiceUnavailable, new StoreBillingUnavailable()),
      UserBusyException ube => this.Error(HttpStatusCode.Conflict, new UserBusy(ube.UserId)),
      Domain.Strava.StravaDayLockedException sdl => this.Error(HttpStatusCode.Conflict,
        new StravaDayLocked(sdl.LocalDate.ToString("yyyy-MM-dd"))),
      Domain.Check.CheckDayLockedException cdl => this.Error(HttpStatusCode.Conflict,
        new HabitDayLocked(cdl.LocalDate.ToString("yyyy-MM-dd"))),
      Domain.Check.CheckNotUndoableException cnu => this.Error(HttpStatusCode.Conflict,
        new CompletionNotUndoable(cnu.Status.ToString().ToLowerInvariant(), cnu.SettledBy)),
      FriendRequestException fre => fre.Error switch
      {
        FriendRequestError.IdRequired => this.Error(HttpStatusCode.Conflict, new FriendRequestIdRequired()),
        FriendRequestError.Resolved => this.Error(HttpStatusCode.Conflict, new FriendRequestResolved()),
        _ => this.Error(HttpStatusCode.Forbidden, new FriendRequestWrongRole()),
      },
      Domain.Apple.AppleUnavailableException aue => this.Error(HttpStatusCode.ServiceUnavailable,
        new AppleUnavailable(aue.Reason == Domain.Apple.AppleUnavailableReason.NotConfigured
          ? "not_configured"
          : "apple_error")),
      Domain.Apple.AppleCodeRejectedException => this.Error(HttpStatusCode.BadRequest, new AppleCodeRejected()),
      Domain.Challenge.ChallengeException ce => this.MapChallenge(ce),
      Auth.HandoffNotAvailableException hna => this.Error(HttpStatusCode.Forbidden,
        new HandoffNotAvailable(hna.Platform, hna.Storefront)),
      _ => throw new AggregateException("Unhandled Exception", e),
    };
  }

  private ActionResult MapChallenge(Domain.Challenge.ChallengeException e) => e.Error switch
  {
    Domain.Challenge.ChallengeError.CircleFull => this.Error(HttpStatusCode.Conflict, new CircleFull()),
    Domain.Challenge.ChallengeError.InviteExpired => this.Error(HttpStatusCode.Gone, new InviteExpired()),
    Domain.Challenge.ChallengeError.InviteLinkRevoked => this.Error(HttpStatusCode.Gone, new InviteLinkRevoked()),
    Domain.Challenge.ChallengeError.InviteCancelled => this.Error(HttpStatusCode.Gone, new InviteCancelled()),
    Domain.Challenge.ChallengeError.NotCircleOwner => this.Error(HttpStatusCode.Forbidden, new NotCircleOwner()),
    Domain.Challenge.ChallengeError.SlotsFull => this.Error(HttpStatusCode.Conflict, new ChallengeSlotsFull
    {
      Tier = e.Slots?.Tier ?? string.Empty,
      Used = e.Slots?.Used ?? 0,
      Limit = e.Slots?.Limit ?? 0,
      NextOpensOn = e.Slots?.NextOpensOn?.ToString("yyyy-MM-dd"),
    }),
    Domain.Challenge.ChallengeError.JoinClosed => this.Error(HttpStatusCode.Conflict, new ChallengeJoinClosed()),
    Domain.Challenge.ChallengeError.StartTooSoon => this.Error(HttpStatusCode.BadRequest,
      new ChallengeStartTooSoon { EarliestStartDate = e.EarliestStartDate?.ToString("yyyy-MM-dd") }),
    Domain.Challenge.ChallengeError.HabitLocked => this.Error(HttpStatusCode.Conflict, new ChallengeHabitLocked()),
    Domain.Challenge.ChallengeError.AlreadyNudged => this.Error(HttpStatusCode.Conflict, new AlreadyNudged()),
    _ => this.Error(HttpStatusCode.Conflict, new NudgeNotAllowed { Reason = e.Reason ?? string.Empty }),
  };

  private ActionResult<T> MapException<T>(Exception e)
  {
    return this.MapException(e);
  }

  protected ActionResult ReturnUnitNullableResult(Result<Unit?> ent, EntityNotFound notFound)
  {
    if (ent.IsSuccess())
    {
      var suc = ent.Get();
      return suc == null ? this.Error(HttpStatusCode.NotFound, notFound) : this.NoContent();
    }

    var e = ent.FailureOrDefault();
    return this.MapException(e);
  }

  protected ActionResult ReturnUnitResult(Result<Unit> ent)
  {
    if (ent.IsSuccess()) return this.NoContent();
    var e = ent.FailureOrDefault();
    return this.MapException(e);
  }

  protected ActionResult<T> ReturnNullableResult<T>(Result<T?> entity, EntityNotFound notFound)
  {
    if (entity.IsSuccess())
    {
      var suc = entity.Get();
      return suc == null ? this.Error<T>(HttpStatusCode.NotFound, notFound) : this.Ok(suc);
    }

    var e = entity.FailureOrDefault();
    return this.MapException<T>(e);
  }

  protected ActionResult<T> ReturnResult<T>(Result<T> entity)
  {
    return entity.IsSuccess()
      ? this.Ok(entity.Get())
      : this.MapException<T>(entity.FailureOrDefault());
  }


  protected Result<Unit> Guard(string? target)
  {
    if (target != null && this.Sub() == target) return new Unit();
    return new Unauthorized(
      "You are not authorized to access this resource",
      [new("sub", this.Sub() ?? "none")],
      [new("sub", target ?? "none")]
    ).ToException();
  }

  protected Task<Result<Unit>> GuardAsync(string? target)
  {
    return Task.FromResult(this.Guard(target));
  }

  protected Result<Unit> GuardOrAll(string? target, string field, params string[] value)
  {
    if (
      (target != null && this.Sub() == target)
      ||
      h.HasAll(this.HttpContext.User, field, value)
    ) return new Unit().ToResult();
    h.Logger.LogInformation(
      "Auth Failed (All): Target: {Target}, Sub: {Sub}, Field: {Field}, Value: {@Value}, Target Pass: {TargetPass}, Field Pass: {FieldPass}",
      target, this.Sub(), field, value, target != null && this.Sub() == target,
      h.HasAny(this.HttpContext.User, field, value));
    return new Unauthorized("You are not authorized to access this resource",
      h.FieldToScope(this.HttpContext.User, field)
        .Select(x => new Scope(field, x)).ToArray(),
      value.Select(x => new Scope(field, x)).ToArray()
    ).ToException();
  }

  protected Task<Result<Unit>> GuardOrAllAsync(string? target, string field, params string[] value)
  {
    return Task.FromResult(this.GuardOrAll(target, field, value));
  }

  protected Result<Unit> GuardOrAny(string? target, string field, params string[] value)
  {
    if (
      (target != null && this.Sub() == target)
      ||
      h.HasAny(this.HttpContext.User, field, value)
    ) return new Unit().ToResult();

    h.Logger.LogInformation(
      "Auth Failed (Any): Target: {Target}, Sub: {Sub}, Field: {Field}, Value: {@Value}, Target Pass: {TargetPass}, Field Pass: {FieldPass}",
      target, this.Sub(), field, value, target != null && this.Sub() == target,
      h.HasAny(this.HttpContext.User, field, value));
    return new Unauthorized("You are not authorized to access this resource",
      h.FieldToScope(this.HttpContext.User, field)
        .Select(x => new Scope(field, x)).ToArray(),
      value.Select(x => new Scope(field, x)).ToArray()
    ).ToException();
  }

  protected Task<Result<Unit>> GuardOrAnyAsync(string? target, string field, params string[] value)
  {
    return Task.FromResult(this.GuardOrAny(target, field, value));
  }

  protected string? Sub() => this.HttpContext.User?.Identity?.Name;
}
