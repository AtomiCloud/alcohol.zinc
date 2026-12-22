using App.Modules.Auth;
using App.StartUp.Options;
using Domain.Subscription;

namespace UnitTest.Handoff;

// The routing rule with the shipped config: web checkout only for a confirmed US iPhone storefront;
// every other storefront, US Android and an unknown storefront buy through the store. A user who
// already pays always gets manage. Builds without store billing keep the variants they know.
public class CtaMatrixTests
{
  // As in App/Config/settings.yaml.
  private static readonly Dictionary<string, CtaPlatformOption> Shipped = new()
  {
    ["ios"] = new CtaPlatformOption { SubscribeAllowed = ["US"] },
    ["android"] = new CtaPlatformOption { SubscribeAllowed = [] },
  };

  private static string Route(string platform, string? storefront, SubscriptionSource? holder = null,
    bool storeBilling = true, Dictionary<string, CtaPlatformOption>? cta = null) =>
    CtaMatrix.Resolve(holder, platform, storefront, cta ?? Shipped, storeBilling);

  [Theory]
  [InlineData("US")]
  [InlineData("us")]
  public void USiPhone_GoesToTheWeb(string storefront)
  {
    Route("ios", storefront).Should().Be(CtaVariants.Web);
  }

  [Theory]
  [InlineData("ios", "SG")]
  [InlineData("ios", "DE")] // EU: no link-out any more
  [InlineData("ios", "FR")]
  [InlineData("ios", "JP")]
  [InlineData("ios", "BR")]
  [InlineData("android", "US")] // US Android uses Google Play
  [InlineData("android", "DE")]
  [InlineData("android", "SG")]
  public void EveryOtherStorefront_BuysInTheStore(string platform, string storefront)
  {
    Route(platform, storefront).Should().Be(CtaVariants.Store);
  }

  [Theory]
  [InlineData("ios", null)]
  [InlineData("ios", "")]
  [InlineData("ios", " ")]
  [InlineData("android", null)]
  public void UnknownStorefront_BuysInTheStore_NeverTheWeb(string platform, string? storefront)
  {
    Route(platform, storefront).Should().Be(CtaVariants.Store);
  }

  // US iPhone moves between the web and the store by config alone.
  [Fact]
  public void USCheckout_SwitchesByConfig()
  {
    var storeOnly = new Dictionary<string, CtaPlatformOption>
    {
      ["ios"] = new() { SubscribeAllowed = [] },
      ["android"] = new() { SubscribeAllowed = ["US"] },
    };

    Route("ios", "US", cta: storeOnly).Should().Be(CtaVariants.Store);
    Route("android", "US", cta: storeOnly).Should().Be(CtaVariants.Web);
  }

  [Theory]
  [InlineData(SubscriptionSource.Web)]
  [InlineData(SubscriptionSource.Apple)]
  [InlineData(SubscriptionSource.Google)]
  public void AnyHolder_IsManage_EvenWithoutAStorefront(SubscriptionSource holder)
  {
    Route("ios", null, holder).Should().Be(CtaVariants.Manage);
    Route("android", "SG", holder, storeBilling: false).Should().Be(CtaVariants.Manage);
  }

  [Fact]
  public void UnknownPlatform_IsNeutral()
  {
    Route("windows", "US").Should().Be(CtaVariants.Neutral);
  }

  // Builds without store billing see subscribe only where the web is allowed, and nothing else.
  [Theory]
  [InlineData("ios", "US", CtaVariants.Subscribe)]
  [InlineData("ios", "DE", CtaVariants.Neutral)]
  [InlineData("ios", null, CtaVariants.Neutral)]
  [InlineData("android", "US", CtaVariants.Neutral)]
  public void OlderBuilds_GetOnlyTheVariantsTheyKnow(string platform, string? storefront, string expected)
  {
    Route(platform, storefront, storeBilling: false).Should().Be(expected);
  }

  [Theory]
  [InlineData(SubscriptionSource.Web, "ios", "US", new[] { CtaActions.ManageWeb, CtaActions.Restore })]
  [InlineData(SubscriptionSource.Web, "ios", "SG", new[] { CtaActions.CancelInApp, CtaActions.Restore })]
  [InlineData(SubscriptionSource.Web, "android", "US", new[] { CtaActions.CancelInApp, CtaActions.Restore })]
  [InlineData(SubscriptionSource.Apple, "ios", "SG",
    new[] { CtaActions.ManageStore, CtaActions.ChangePlan, CtaActions.Restore })]
  [InlineData(SubscriptionSource.Apple, "android", "SG", new[] { CtaActions.ManageStore, CtaActions.Restore })]
  [InlineData(SubscriptionSource.Google, "android", "US",
    new[] { CtaActions.ManageStore, CtaActions.ChangePlan, CtaActions.Restore })]
  [InlineData(SubscriptionSource.Google, "ios", "US", new[] { CtaActions.ManageStore, CtaActions.Restore })]
  public void ManageActions_FollowTheSourceAndPlatform(SubscriptionSource holder, string platform, string storefront,
    string[] expected)
  {
    CtaMatrix.Actions(CtaVariants.Manage, holder, platform, storefront, Shipped).Should().Equal(expected);
  }
}
