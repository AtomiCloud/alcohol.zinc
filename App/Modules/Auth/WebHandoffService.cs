using App.StartUp.Options;
using App.StartUp.Services.Auth;
using App.Utility;
using CSharp_Result;
using Domain.Exceptions;
using Domain.Subscription;
using Domain.User;
using Microsoft.Extensions.Options;

namespace App.Modules.Auth;

// CTA variants for the subscription screen. Unknown values must be treated as
// Neutral by clients, so new variants can ship server-side first.
public static class CtaVariants
{
  public const string Manage = "manage";       // the user already pays: show how to manage that plan
  public const string Subscribe = "subscribe"; // builds without store billing: the web link-out
  public const string Neutral = "neutral";     // no sales button and no web hint
  public const string Web = "web";             // checkout on the web (Airwallex), a confirmed allowed storefront
  public const string Store = "store";         // Apple In-App Purchase or Google Play Billing
}

// What the app may offer next to the plan. The app never infers permission from the variant alone.
public static class CtaActions
{
  public const string CheckoutWeb = "checkout_web";
  public const string CheckoutStore = "checkout_store";
  public const string ManageWeb = "manage_web";       // signed-in web billing
  public const string CancelInApp = "cancel_in_app";  // a web plan where links are not allowed: stop renewal only
  public const string ManageStore = "manage_store";   // the store's subscription page
  public const string ChangePlan = "change_plan";     // within the store that bills, on its own platform
  public const string Restore = "restore";
}

// Thrown when a caller in a restricted storefront (neutral CTA) asks for a
// handoff URL; mapped to 403 in AtomiControllerBase.MapException.
public class HandoffNotAvailableException(string platform, string? storefront)
  : Exception("Web handoff is not available for this platform/storefront")
{
  public string Platform { get; } = platform;
  public string? Storefront { get; } = storefront;
}

public record SubscriptionCta(string Variant, string Tier, SubscriptionSource? Source, List<string> AllowedActions);

public record WebHandoff(string Url, int ExpiresInSeconds);

public interface IWebHandoffService
{
  // storeBilling: the app can buy through Apple or Google. Older builds get the variants they know.
  Task<Result<SubscriptionCta>> ResolveCta(string userId, string platform, string? storefront, bool storeBilling);

  // A signed-in web billing link, only where the web is allowed: web checkout for a free user, or
  // managing a web plan. tier preselects the plan on the checkout page.
  Task<Result<WebHandoff>> CreateHandoff(string userId, string platform, string? storefront, string? tier = null);
}

// Pure steering-rule decision, extracted for direct unit testing. The web is an
// allowlist that fails closed; store billing is allowed everywhere, including
// an unknown storefront.
public static class CtaMatrix
{
  // Only a confirmed storefront on the platform's allowlist may see the web.
  public static bool WebAllowed(string platform, string? storefront,
    IReadOnlyDictionary<string, CtaPlatformOption> cta) =>
    !string.IsNullOrWhiteSpace(storefront)
    && cta.TryGetValue(platform.ToLowerInvariant(), out var p)
    && p.SubscribeAllowed.Contains(storefront, StringComparer.OrdinalIgnoreCase);

  // holder: the source that bills the user now (EffectiveSubscription.Holder), null when nothing does.
  public static string Resolve(SubscriptionSource? holder, string platform, string? storefront,
    IReadOnlyDictionary<string, CtaPlatformOption> cta, bool storeBilling)
  {
    // Managing an existing plan is permitted in every storefront.
    if (holder != null) return CtaVariants.Manage;
    if (!cta.ContainsKey(platform.ToLowerInvariant())) return CtaVariants.Neutral;
    var web = WebAllowed(platform, storefront, cta);
    if (!storeBilling) return web ? CtaVariants.Subscribe : CtaVariants.Neutral;
    return web ? CtaVariants.Web : CtaVariants.Store;
  }

  public static List<string> Actions(string variant, SubscriptionSource? holder, string platform, string? storefront,
    IReadOnlyDictionary<string, CtaPlatformOption> cta)
  {
    var restore = CtaActions.Restore;
    return variant switch
    {
      CtaVariants.Web => [CtaActions.CheckoutWeb, restore],
      CtaVariants.Store => [CtaActions.CheckoutStore, restore],
      CtaVariants.Subscribe => [CtaActions.CheckoutWeb],
      CtaVariants.Manage => holder switch
      {
        // Outside the allowed web storefronts a web plan can only stop renewing in the app: no link,
        // no plan change.
        SubscriptionSource.Web => WebAllowed(platform, storefront, cta)
          ? [CtaActions.ManageWeb, restore]
          : [CtaActions.CancelInApp, restore],
        SubscriptionSource.Apple => platform.Equals("ios", StringComparison.OrdinalIgnoreCase)
          ? [CtaActions.ManageStore, CtaActions.ChangePlan, restore]
          : [CtaActions.ManageStore, restore],
        _ => platform.Equals("android", StringComparison.OrdinalIgnoreCase)
          ? [CtaActions.ManageStore, CtaActions.ChangePlan, restore]
          : [CtaActions.ManageStore, restore],
      },
      _ => []
    };
  }
}

public class WebHandoffService(
  ISubscriptionRepository subscriptions,
  ISubscriptionPlanProvider plans,
  IUserService userService,
  IAuthManagement authManagement,
  IOptionsMonitor<WebPortalOption> options,
  ILogger<WebHandoffService> logger
) : IWebHandoffService
{
  public Task<Result<SubscriptionCta>> ResolveCta(string userId, string platform, string? storefront,
    bool storeBilling)
  {
    var opt = options.CurrentValue;
    var now = DateTime.UtcNow;
    return subscriptions.GetByUserId(userId)
      .Then(sub =>
      {
        var holder = EffectiveSubscription.Holder(sub, plans, now);
        var variant = CtaMatrix.Resolve(holder, platform, storefront, opt.Cta, storeBilling);
        var tier = EffectiveSubscription.Resolve(sub, plans, now)?.Record.Tier ?? SubscriptionService.FreeTier;
        return new SubscriptionCta(variant, tier, holder,
          CtaMatrix.Actions(variant, holder, platform, storefront, opt.Cta));
      }, Errors.MapNone);
  }

  public async Task<Result<WebHandoff>> CreateHandoff(string userId, string platform, string? storefront,
    string? tier = null)
  {
    var opt = options.CurrentValue;

    // Same rule for every build: the web only where it is allowed, and never for a store plan.
    var ctaRes = await this.ResolveCta(userId, platform, storefront, storeBilling: true);
    if (!ctaRes.IsSuccess()) return ctaRes.FailureOrDefault()!;
    var actions = ctaRes.Get().AllowedActions;
    if (!actions.Contains(CtaActions.CheckoutWeb) && !actions.Contains(CtaActions.ManageWeb))
      return new HandoffNotAvailableException(platform, storefront);

    var userRes = await userService.GetById(userId);
    if (!userRes.IsSuccess()) return userRes.FailureOrDefault()!;
    var user = userRes.Get();
    if (user == null)
      return new NotFoundException("User not found", typeof(User), userId);
    var email = user.Principal.Record.Email;
    if (string.IsNullOrWhiteSpace(email))
      return new App.Error.V1.ValidationError(
        "User has no email on record; a web login link cannot be minted",
        new Dictionary<string, string[]> { ["email"] = ["missing"] }).ToException();

    var redirect = tier != null && actions.Contains(CtaActions.CheckoutWeb)
      ? $"{opt.RedirectPath}/checkout?tier={Uri.EscapeDataString(tier)}" // argon shows the total before paying
      : opt.RedirectPath;
    logger.LogInformation("Creating web handoff for user {UserId}", userId);
    return await authManagement
      .CreateOneTimeToken(email, opt.OttExpirySeconds)
      .Then(token => new WebHandoff(BuildUrl(opt, token, email, redirect), opt.OttExpirySeconds),
        Errors.MapNone);
  }

  // Query param names deliberately match Logto's signIn extraParams keys
  // (one_time_token, login_hint) so the argon landing page can forward them
  // verbatim; `redirect` is the same-origin path to land on after sign-in.
  private static string BuildUrl(WebPortalOption opt, string token, string email, string redirect)
  {
    var query = $"one_time_token={Uri.EscapeDataString(token)}"
                + $"&login_hint={Uri.EscapeDataString(email)}"
                + $"&redirect={Uri.EscapeDataString(redirect)}";
    return $"{opt.Scheme}://{opt.Host}{opt.HandoffPath}?{query}";
  }
}
