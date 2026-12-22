using System.Net.Mime;
using App.Modules.Auth;
using App.Modules.Auth.API.V1;
using App.Modules.Common;
using App.StartUp.Options;
using App.StartUp.Services.Auth;
using App.Utility;
using Asp.Versioning;
using CSharp_Result;
using Domain.Subscription;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace App.Modules.Subscription.API.V1;

[ApiVersion(1.0)]
[ApiController]
[Consumes(MediaTypeNames.Application.Json)]
[Route("api/v{version:apiVersion}/[controller]")]
public class SubscriptionController(
  ISubscriptionRepository subscriptionRepository,
  ISubscriptionManagementService managementService,
  IWebHandoffService webHandoffService,
  IAuthHelper authHelper,
  SubscribeReqValidator subscribeValidator,
  ChangeTierReqValidator changeTierValidator,
  KeepHabitsReqValidator keepHabitsValidator,
  SubscriptionEventQueryValidator eventQueryValidator,
  ISubscriptionEventRepository events,
  Domain.Habit.IHabitPauseService habitPause,
  WebHandoffReqValidator webHandoffValidator,
  Microsoft.Extensions.Options.IOptionsMonitor<SubscriptionOption> subscriptionOptions,
  ISubscriptionPlanProvider plans,
  Domain.Protection.IFreezeCapService freezes,
  IStoreBillingService storeBilling,
  ISubscriptionCheckoutRepository checkouts,
  ISubscriptionConflictRepository conflicts,
  CheckoutReqValidator checkoutValidator,
  CheckoutUpdateReqValidator checkoutUpdateValidator
) : AtomiControllerBase(authHelper)
{
  // Public plan catalog for the pricing page — the single source of truth for
  // tiers, caps and prices (marketing presentation stays in the frontend).
  // The literal "plans" segment wins over the {userId} route by ASP.NET
  // routing precedence.
  [AllowAnonymous, HttpGet("plans")]
  [ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
  public async Task<ActionResult<List<PlanRes>>> Plans()
  {
    var result = await freezes.PolicyActive()
      .Then(active => subscriptionOptions.CurrentValue.ToPlansRes(
        active ? Domain.Protection.FreezePolicies.StarterWeeklyV1 : null), Errors.MapNone);
    return this.ReturnResult(result);
  }

  // Which subscription CTA the app may show for this platform + storefront.
  // Server-decided so steering rules can change per landscape without an app
  // release; clients treat unknown variants as neutral. storeBilling=true: the
  // build can buy through Apple or Google (web | store | manage | neutral);
  // without it, older builds get subscribe | manage | neutral.
  [Authorize, HttpGet("{userId}/cta")]
  public async Task<ActionResult<SubscriptionCtaRes>> Cta(string userId, [FromQuery] SubscriptionCtaQuery query)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => webHandoffValidator.ValidateAsyncResult(
        new WebHandoffReq(query.Platform ?? string.Empty, query.Storefront), "Invalid CTA query"))
      .ThenAwait(q => webHandoffService.ResolveCta(userId, q.Platform, q.Storefront, query.StoreBilling ?? false))
      .Then(c => new SubscriptionCtaRes(c.Variant, c.Tier, c.Source?.ToString().ToLowerInvariant(),
        c.AllowedActions, DateTime.UtcNow), Errors.MapNone);

    return this.ReturnResult(result);
  }

  [Authorize, HttpGet("{userId}")]
  public async Task<ActionResult<SubscriptionRes>> Get(string userId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => this.View(userId));

    return this.ReturnResult(result);
  }

  // Re-reads the store plan from RevenueCat (after a purchase, on restore, on app open and on
  // "Check status"), then answers like Get. 503 when store billing isn't configured.
  [Authorize, HttpPost("{userId}/sync")]
  public async Task<ActionResult<SubscriptionRes>> Sync(string userId)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => storeBilling.Sync(userId))
      .ThenAwait(_ => this.View(userId));

    return this.ReturnResult(result);
  }

  // Reserves a purchase before checkout opens and says where to pay: the store (with the product to
  // buy) or the web (with a signed-in checkout link). Rechecks the route on every tap. 409 while
  // another source bills the user or has a payment in flight; 403 where neither is allowed.
  [Authorize, HttpPost("{userId}/checkout")]
  public async Task<ActionResult<CheckoutRes>> Checkout(string userId, [FromBody] CheckoutReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => checkoutValidator.ValidateAsyncResult(req, "Invalid CheckoutReq"))
      .ThenAwait(r => this.StartCheckout(userId, r));

    return this.ReturnResult(result);
  }

  // The store reported a pending payment (Ask to Buy, Google pending), or the purchase was
  // cancelled, failed or its notice dismissed.
  [Authorize, HttpPost("{userId}/checkout/{attemptId:guid}")]
  public async Task<ActionResult<SubscriptionRes>> UpdateCheckout(string userId, Guid attemptId,
    [FromBody] CheckoutUpdateReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => checkoutUpdateValidator.ValidateAsyncResult(req, "Invalid CheckoutUpdateReq"))
      .ThenAwait(r => storeBilling.UpdateCheckout(userId, attemptId, r.Result == "pending"))
      .ThenAwait(_ => this.View(userId));

    return this.ReturnResult(result);
  }

  private async Task<Result<CheckoutRes>> StartCheckout(string userId, CheckoutReq req)
  {
    var ctaRes = await webHandoffService.ResolveCta(userId, req.Platform, req.Storefront, storeBilling: true);
    if (!ctaRes.IsSuccess()) return ctaRes.FailureOrDefault()!;
    var cta = ctaRes.Get();
    var storeSource = req.Platform == "ios" ? SubscriptionSource.Apple : SubscriptionSource.Google;

    var route = cta.Variant switch
    {
      CtaVariants.Web => SubscriptionSource.Web,
      CtaVariants.Store => storeSource,
      // A store plan changes plan in its own store; StartCheckout refuses every other holder.
      CtaVariants.Manage when cta.AllowedActions.Contains(CtaActions.ChangePlan) => storeSource,
      CtaVariants.Manage => cta.Source ?? SubscriptionSource.Web,
      _ => (SubscriptionSource?)null
    };
    if (route == null) return new HandoffNotAvailableException(req.Platform, req.Storefront);

    var attemptRes = await storeBilling.StartCheckout(userId, req.Tier, route.Value);
    if (!attemptRes.IsSuccess()) return attemptRes.FailureOrDefault()!;
    var attempt = attemptRes.Get();
    var tier = subscriptionOptions.CurrentValue.Tiers[req.Tier];

    if (route != SubscriptionSource.Web)
      return new CheckoutRes(attempt.Id, CtaVariants.Store, req.Tier, tier.StoreProductId,
        storeSource == SubscriptionSource.Google ? tier.StoreBasePlanId : null, null, null, tier.PriceCents,
        tier.Currency);

    return await webHandoffService.CreateHandoff(userId, req.Platform, req.Storefront, req.Tier)
      .Then(h => new CheckoutRes(attempt.Id, CtaVariants.Web, req.Tier, null, null, h.Url,
        DateTime.UtcNow.AddSeconds(h.ExpiresInSeconds), tier.PriceCents, tier.Currency), Errors.MapNone);
  }

  private async Task<Result<SubscriptionRes>> View(string userId)
  {
    var row = await subscriptionRepository.GetByUserId(userId);
    if (!row.IsSuccess()) return row.FailureOrDefault()!;
    var open = await checkouts.GetOpen(userId);
    if (!open.IsSuccess()) return open.FailureOrDefault()!;
    var support = await conflicts.HasOpen(userId);
    if (!support.IsSuccess()) return support.FailureOrDefault()!;
    return SubscriptionMapper.ToRes(userId, row.Get(), plans, open.Get(), support.Get(), DateTime.UtcNow);
  }

  [Authorize, HttpPost("{userId}/subscribe")]
  public async Task<ActionResult<SubscriptionRes>> Subscribe(string userId, [FromBody] SubscribeReq req)
  {
    var now = DateTime.UtcNow;
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => subscribeValidator.ValidateAsyncResult(req, "Invalid SubscribeReq"))
      .ThenAwait(r => managementService.Subscribe(userId, r.Tier))
      .Then(sub => EffectiveSubscription.Resolve(sub, plans, now)?.ToRes() ?? SubscriptionMapper.ToFreeRes(userId), Errors.MapNone);

    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}/cancel")]
  public async Task<ActionResult<SubscriptionRes>> Cancel(string userId)
  {
    var now = DateTime.UtcNow;
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => managementService.Cancel(userId))
      .Then(sub => EffectiveSubscription.Resolve(sub, plans, now)?.ToRes() ?? SubscriptionMapper.ToFreeRes(userId), Errors.MapNone);

    return this.ReturnResult(result);
  }

  // The user's subscription history, newest first. limit 1..50 (default 20), skip >= 0.
  [Authorize, HttpGet("{userId}/events")]
  public async Task<ActionResult<List<SubscriptionEventRes>>> Events(string userId,
    [FromQuery] SubscriptionEventQuery query)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => eventQueryValidator.ValidateAsyncResult(query, "Invalid SubscriptionEventQuery"))
      .ThenAwait(q => events.Search(q.ToDomain(userId)))
      .Then(list => list.Select(e => e.ToRes()).ToList(), Errors.MapNone);

    return this.ReturnResult(result);
  }

  // What dropping to tier does to the user's habits: which stay within its limit and which are
  // paused, the streak each paused one loses, and the proofs it suspends.
  [Authorize, HttpGet("{userId}/downgrade-preview")]
  public async Task<ActionResult<DowngradePreviewRes>> DowngradePreview(string userId, [FromQuery] string tier)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => changeTierValidator.ValidateAsyncResult(new ChangeTierReq(tier), "Invalid tier"))
      .ThenAwait(r => habitPause.Preview(userId, r.Tier))
      .Then(p => p.ToRes(), Errors.MapNone);

    return this.ReturnResult(result);
  }

  // Saves the habits to keep active when the scheduled downgrade or cancel lands (the rest are
  // paused then). 400 when nothing is scheduled, a habit isn't a live one of the user's, or there
  // are more than the new plan allows. Undoing the downgrade clears the choice.
  [Authorize, HttpPut("{userId}/keep-habits")]
  public async Task<ActionResult<KeepHabitsRes>> KeepHabits(string userId, [FromBody] KeepHabitsReq req)
  {
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => keepHabitsValidator.ValidateAsyncResult(req, "Invalid KeepHabitsReq"))
      .ThenAwait(r => habitPause.SaveKeep(userId, r.HabitIds))
      .Then(ids => new KeepHabitsRes(ids), Errors.MapNone);

    return this.ReturnResult(result);
  }

  [Authorize, HttpPost("{userId}/change-tier")]
  public async Task<ActionResult<SubscriptionRes>> ChangeTier(string userId, [FromBody] ChangeTierReq req)
  {
    var now = DateTime.UtcNow;
    var result = await this.GuardAsync(userId)
      .ThenAwait(_ => changeTierValidator.ValidateAsyncResult(req, "Invalid ChangeTierReq"))
      .ThenAwait(r => managementService.ChangeTier(userId, r.Tier))
      .Then(sub => EffectiveSubscription.Resolve(sub, plans, now)?.ToRes() ?? SubscriptionMapper.ToFreeRes(userId), Errors.MapNone);

    return this.ReturnResult(result);
  }
}
