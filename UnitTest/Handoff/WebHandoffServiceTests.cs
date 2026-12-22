using App.Modules.Auth;
using App.StartUp.Options;
using Domain.Exceptions;
using Domain.Subscription;
using Microsoft.Extensions.Logging.Abstractions;
using UnitTest.Subscription;

namespace UnitTest.Handoff;

// WebHandoffService: URL composition/encoding, expiry passthrough, and the
// guard rails (neutral callers refused, missing user -> not found, Logto
// failures propagate as failed Results).
public class WebHandoffServiceTests
{
  private const string Sub = "user-sub-1";

  private static WebPortalOption Opt(string[]? ios = null) => new()
  {
    Scheme = "https",
    Host = "portal.example.com",
    HandoffPath = "/auth/handoff",
    RedirectPath = "/billing",
    OttExpirySeconds = 300,
    Cta = new Dictionary<string, CtaPlatformOption>
    {
      ["ios"] = new() { SubscribeAllowed = ios ?? ["US"] },
      ["android"] = new() { SubscribeAllowed = [] },
    },
  };

  private static WebHandoffService Svc(
    string tier = "free",
    Domain.User.User? user = null,
    FakeAuthManagement? auth = null,
    WebPortalOption? opt = null,
    SubscriptionSource source = SubscriptionSource.Web)
    => new(
      tier == "free"
        ? new FakeSubscriptionRepository()
        : new FakeSubscriptionRepository(new UserSubscriptionPrincipal
        {
          Id = Guid.NewGuid(), CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
          Record = new UserSubscriptionRecord
          {
            UserId = Sub, Tier = tier, Status = SubscriptionStatus.Active, Source = source,
            PeriodStart = DateTime.UtcNow.AddDays(-1), PeriodEnd = DateTime.UtcNow.AddDays(29),
            CancelAtPeriodEnd = false
          }
        }),
      FakePlanProvider.Default(),
      new FakeUserService(user),
      auth ?? new FakeAuthManagement("tok"),
      new FakeOptionsMonitor(opt ?? Opt()),
      NullLogger<WebHandoffService>.Instance);

  [Fact]
  public async Task CreateHandoff_ComposesMagicLinkUrl()
  {
    var auth = new FakeAuthManagement("the-token");
    var svc = Svc(user: Users.Make(Sub, "testuser@lazytax.club"), auth: auth);

    var result = await svc.CreateHandoff(Sub, "ios", "US");

    result.IsSuccess().Should().BeTrue();
    var handoff = (WebHandoff)result;
    handoff.Url.Should().Be(
      "https://portal.example.com/auth/handoff"
      + "?one_time_token=the-token"
      + "&login_hint=testuser%40lazytax.club"
      + "&redirect=%2Fbilling");
    handoff.ExpiresInSeconds.Should().Be(300);
  }

  [Fact]
  public async Task CreateHandoff_EncodesPlusInEmail()
  {
    var svc = Svc(user: Users.Make(Sub, "test+tag@lazytax.club"));

    var result = await svc.CreateHandoff(Sub, "ios", "US");

    ((WebHandoff)result).Url.Should().Contain("login_hint=test%2Btag%40lazytax.club");
  }

  [Fact]
  public async Task CreateHandoff_PassesConfiguredExpiryToLogto()
  {
    var auth = new FakeAuthManagement("tok");
    var opt = Opt();
    opt.OttExpirySeconds = 120;
    var svc = Svc(user: Users.Make(Sub, "a@b.co"), auth: auth, opt: opt);

    var result = await svc.CreateHandoff(Sub, "ios", "US");

    result.IsSuccess().Should().BeTrue();
    auth.CreateOneTimeTokenCalls.Should().ContainSingle()
      .Which.Should().Be(("a@b.co", 120));
    ((WebHandoff)result).ExpiresInSeconds.Should().Be(120);
  }

  [Fact]
  public async Task CreateHandoff_WebPlanInAllowedStorefront_ManagesWithoutPlanPreselect()
  {
    var auth = new FakeAuthManagement("tok");
    var svc = Svc(tier: "pro", user: Users.Make(Sub, "a@b.co"), auth: auth);

    var result = await svc.CreateHandoff(Sub, "ios", "US", "ultimate");

    ((WebHandoff)result).Url.Should().EndWith("&redirect=%2Fbilling");
  }

  [Fact]
  public async Task CreateHandoff_FreeUserWithPlan_LandsOnThatPlansCheckout()
  {
    var svc = Svc(user: Users.Make(Sub, "a@b.co"));

    var result = await svc.CreateHandoff(Sub, "ios", "US", "ultimate");

    ((WebHandoff)result).Url.Should().EndWith("&redirect=%2Fbilling%2Fcheckout%3Ftier%3Dultimate");
  }

  // Screen 4.4: outside the allowed storefronts a web plan may only stop renewing in the app.
  [Theory]
  [InlineData("ios", "SG")]
  [InlineData("ios", "DE")]
  [InlineData("android", "US")]
  [InlineData("ios", null)]
  public async Task CreateHandoff_WebPlanOutsideAllowedStorefront_IsRefused(string platform, string? storefront)
  {
    var auth = new FakeAuthManagement("tok");
    var svc = Svc(tier: "pro", user: Users.Make(Sub, "a@b.co"), auth: auth);

    var result = await svc.CreateHandoff(Sub, platform, storefront);

    result.FailureOrDefault().Should().BeOfType<HandoffNotAvailableException>();
    auth.CreateOneTimeTokenCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task CreateHandoff_StorePlan_IsRefusedEvenInTheUS()
  {
    var svc = Svc(tier: "pro", user: Users.Make(Sub, "a@b.co"), source: SubscriptionSource.Apple);

    var result = await svc.CreateHandoff(Sub, "ios", "US");

    result.FailureOrDefault().Should().BeOfType<HandoffNotAvailableException>();
  }

  [Fact]
  public async Task CreateHandoff_NeutralCaller_IsRefused()
  {
    var auth = new FakeAuthManagement("tok");
    var svc = Svc(user: Users.Make(Sub, "a@b.co"), auth: auth);

    var result = await svc.CreateHandoff(Sub, "ios", "SG");

    result.IsSuccess().Should().BeFalse();
    result.FailureOrDefault().Should().BeOfType<HandoffNotAvailableException>();
    auth.CreateOneTimeTokenCalls.Should().BeEmpty();
  }

  [Fact]
  public async Task CreateHandoff_MissingUser_IsNotFound()
  {
    var svc = Svc(user: null);

    var result = await svc.CreateHandoff(Sub, "ios", "US");

    result.IsSuccess().Should().BeFalse();
    result.FailureOrDefault().Should().BeOfType<NotFoundException>();
  }

  [Fact]
  public async Task CreateHandoff_LogtoFailure_PropagatesAsFailedResult()
  {
    var boom = new HttpRequestException("logto down");
    var svc = Svc(user: Users.Make(Sub, "a@b.co"), auth: new FakeAuthManagement(boom));

    var result = await svc.CreateHandoff(Sub, "ios", "US");

    result.IsSuccess().Should().BeFalse();
    result.FailureOrDefault().Should().Be(boom);
  }

  [Fact]
  public async Task ResolveCta_WebPlanOutsideUS_CanOnlyCancelInApp()
  {
    var svc = Svc(tier: "pro");

    var cta = (SubscriptionCta)await svc.ResolveCta(Sub, "ios", "SG", storeBilling: true);

    cta.Variant.Should().Be(CtaVariants.Manage);
    cta.Tier.Should().Be("pro");
    cta.Source.Should().Be(SubscriptionSource.Web);
    cta.AllowedActions.Should().Equal(CtaActions.CancelInApp, CtaActions.Restore);
  }

  [Fact]
  public async Task ResolveCta_FreeUnknownStorefront_BuysInTheStore()
  {
    var svc = Svc(tier: "free");

    var cta = (SubscriptionCta)await svc.ResolveCta(Sub, "ios", null, storeBilling: true);

    cta.Should().BeEquivalentTo(new SubscriptionCta(CtaVariants.Store, "free", null,
      [CtaActions.CheckoutStore, CtaActions.Restore]));
  }
}
