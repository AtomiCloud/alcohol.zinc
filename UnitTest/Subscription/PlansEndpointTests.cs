using App.Modules.Proof.API.V1;
using App.Modules.Subscription.API.V1;
using App.StartUp.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;

namespace UnitTest.Subscription;

// The public plan catalog: what the pricing page renders. Shape and the
// unlimited-flag mapping are pinned so a config or mapper change that would
// break the page (or leak the int.MaxValue sentinel) fails here first.
public class PlansEndpointTests
{
  private static SubscriptionOption Options() => new()
  {
    RenewalEnabled = false,
    GracePeriodDays = 7,
    Tiers = new Dictionary<string, SubscriptionTierOption>
    {
      ["ultimate"] = new()
      {
        PriceCents = 799,
        Currency = "USD",
        HabitsMax = int.MaxValue,
        SkipsMonthly = 60,
        VacationWindowsYearly = 12,
        FreezeBase = 30
      },
      ["free"] = new()
      {
        PriceCents = 0,
        Currency = "USD",
        HabitsMax = 2,
        SkipsMonthly = 10,
        VacationWindowsYearly = 0,
        FreezeBase = 0
      },
      ["pro"] = new()
      {
        PriceCents = 499,
        Currency = "USD",
        HabitsMax = 10,
        SkipsMonthly = 20,
        VacationWindowsYearly = 6,
        FreezeBase = 14
      }
    }
  };

  // Product decision (2026-12-22): free = 5 habits, 3 skips a month, no vacation
  // mode, no freezes. Reads the shipped App/Config/settings.yaml, so a config
  // edit that changes what free users get fails here.
  [Fact]
  public void ShippedConfig_FreeTier_IsFiveHabitsThreeSkipsNoVacationNoFreezes()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "App", "Config", "settings.yaml")))
      dir = dir.Parent;
    dir.Should().NotBeNull("the test must find the repository's App/Config/settings.yaml");

    var shipped = new SubscriptionOption();
    new ConfigurationBuilder()
      .AddYamlFile(Path.Combine(dir!.FullName, "App", "Config", "settings.yaml"), optional: false)
      .Build()
      .GetSection("Subscription")
      .Bind(shipped);

    var free = shipped.ToPlansRes().Single(p => p.Key == "free");
    free.PriceCents.Should().Be(0);
    free.HabitsMax.Should().Be(5);
    free.SkipsMonthly.Should().Be(3);
    free.VacationWindowsYearly.Should().Be(0);
    free.FreezeBase.Should().Be(0);
  }

  // Plans own their features. Today: Strava proof on Pro and Ultimate only, both stakes on every
  // plan. Old app builds still read the Strava manifest's minTier, which must stay "pro".
  [Fact]
  public void ShippedConfig_Features_StravaOnPaidPlansStakesEverywhere()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "App", "Config", "settings.yaml")))
      dir = dir.Parent;
    var shipped = new SubscriptionOption();
    new ConfigurationBuilder()
      .AddYamlFile(Path.Combine(dir!.FullName, "App", "Config", "settings.yaml"), optional: false)
      .Build().GetSection("Subscription").Bind(shipped);

    var features = shipped.ToPlansRes().ToDictionary(p => p.Key, p => p.Features);
    features["free"].Should().BeEquivalentTo("stake.money", "stake.friends");
    features["pro"].Should().BeEquivalentTo("proof.strava", "stake.money", "stake.friends");
    features["ultimate"].Should().BeEquivalentTo("proof.strava", "stake.money", "stake.friends");

    var strava = new Domain.Strava.StravaProofPlugin(null!).Manifest.ToRes(shipped);
    strava.Feature.Should().Be("proof.strava");
    strava.MinTier.Should().Be("pro");
    // The app greys out a method that can't measure the goal: Strava has no counts, Check in only done.
    strava.Measures.Should().BeEquivalentTo("done", "time", "distance");
    var manual = new Domain.Proof.ManualProofPlugin().Manifest.ToRes(shipped);
    manual.MinTier.Should().BeNull();
    manual.Measures.Should().BeEquivalentTo("done");
  }

  // Renewals charge real cards, so the worker runs only where it is turned on on purpose:
  // pichu (Airwallex demo). The base file keeps every other landscape off.
  [Theory]
  [InlineData(null, false)]
  [InlineData("pichu", true)]
  [InlineData("pikachu", false)]
  [InlineData("raichu", false)]
  public void ShippedConfig_RenewalEnabled_OnlyOnPichu(string? landscape, bool expected)
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "App", "Config", "settings.yaml")))
      dir = dir.Parent;
    dir.Should().NotBeNull("the test must find the repository's App/Config/settings.yaml");

    var config = Path.Combine(dir!.FullName, "App", "Config");
    var builder = new ConfigurationBuilder().AddYamlFile(Path.Combine(config, "settings.yaml"), optional: false);
    if (landscape != null)
      builder.AddYamlFile(Path.Combine(config, $"settings.{landscape}.yaml"), optional: false);

    var shipped = new SubscriptionOption();
    builder.Build().GetSection("Subscription").Bind(shipped);

    shipped.RenewalEnabled.Should().Be(expected);
  }

  [Fact]
  public void Plans_OrderedCheapestFirst()
  {
    var plans = Options().ToPlansRes();
    plans.Select(p => p.Key).Should().ContainInOrder("free", "pro", "ultimate");
  }

  [Fact]
  public void Plans_MapAllCapsAndPrices()
  {
    var plans = Options().ToPlansRes();
    var pro = plans.Single(p => p.Key == "pro");
    pro.PriceCents.Should().Be(499);
    pro.Currency.Should().Be("USD");
    pro.HabitsMax.Should().Be(10);
    pro.HabitsUnlimited.Should().BeFalse();
    pro.SkipsMonthly.Should().Be(20);
    pro.VacationWindowsYearly.Should().Be(6);
    pro.FreezeBase.Should().Be(14);
  }

  [Fact]
  public void Plans_UnlimitedHabits_ExposedAsFlagNotSentinel()
  {
    var ultimate = Options().ToPlansRes().Single(p => p.Key == "ultimate");
    ultimate.HabitsUnlimited.Should().BeTrue();
    ultimate.HabitsMax.Should().BeNull("no client should ever render int.MaxValue");
  }

  [Fact]
  public void Plans_Endpoint_IsAnonymous()
  {
    // The pricing page is public; this endpoint must never require auth.
    var method = typeof(SubscriptionController).GetMethod(nameof(SubscriptionController.Plans))!;
    method.GetCustomAttributes(typeof(AllowAnonymousAttribute), false)
      .Should().NotBeEmpty("the plan catalog powers the public pricing page");
  }
}
