using System.Text.Json;
using App.Modules.Subscription;
using App.Modules.Subscription.API.V1;
using Domain.Subscription;

namespace UnitTest.Subscription;

// What zinc reads from RevenueCat, and what the app is told.
public class RevenueCatWebhookTests
{
  [Theory]
  [InlineData("s3cret-value", true)]
  [InlineData("Bearer s3cret-value", true)]
  [InlineData("s3cret-valuX", false)]
  [InlineData("bearer s3cret-value", false)]
  [InlineData("", false)]
  public void Webhook_AcceptsOnlyTheConfiguredAuthorization(string header, bool ok)
  {
    RevenueCatController.Authorized(header, "s3cret-value").Should().Be(ok);
  }

  [Fact]
  public void Parse_Transfer_TouchesBothRealUsers_NeverAnAnonymousId()
  {
    var body = JsonDocument.Parse("""
      {"api_version":"1.0","event":{"id":"e1","type":"TRANSFER","event_timestamp_ms":1766400000000,
       "app_user_id":"$RCAnonymousID:abc","transferred_from":["user-a","$RCAnonymousID:abc"],"transferred_to":["user-b"]}}
      """).RootElement;

    var e = RevenueCatWebhookParser.Parse(body)!;

    e.UserIds.Should().Equal("user-a", "user-b");
    e.Hint.OccurredAt.Should().Be(new DateTime(2025, 12, 22, 10, 40, 0, DateTimeKind.Utc));
  }

  [Theory]
  [InlineData("""{"event":{"type":"RENEWAL","event_timestamp_ms":1}}""")]
  [InlineData("""{"event":{"id":"e","type":"RENEWAL"}}""")]
  [InlineData("""{"api_version":"1.0"}""")]
  [InlineData("[]")]
  public void Parse_MalformedBody_IsNull(string json)
  {
    RevenueCatWebhookParser.Parse(JsonDocument.Parse(json).RootElement).Should().BeNull();
  }

  [Fact]
  public void Customer_ReadsAppleAndGoogle_IgnoresPromotional()
  {
    var root = JsonDocument.Parse("""
      {"subscriber":{
        "entitlements":{"pro":{"product_identifier":"pro_monthly","expires_date":"2027-01-22T00:00:00Z"}},
        "subscriptions":{
          "pro_monthly":{"store":"play_store","purchase_date":"2026-12-22T00:00:00Z","expires_date":"2027-01-22T00:00:00Z",
            "billing_issues_detected_at":null,"auto_resume_date":"2027-02-22T00:00:00Z","store_transaction_id":"GPA.1..0"},
          "ultimate_monthly":{"store":"app_store","purchase_date":"2026-11-01T00:00:00Z","expires_date":"2026-12-01T00:00:00Z",
            "unsubscribe_detected_at":"2026-11-20T00:00:00Z","store_transaction_id":2000000000000001},
          "rc_promo_pro":{"store":"promotional","purchase_date":"2026-12-01T00:00:00Z","expires_date":"2027-12-01T00:00:00Z"}}}}
      """).RootElement;

    var c = RevenueCatApi.ParseCustomer(root);

    c.Entitlements.Should().Equal(new Dictionary<string, string> { ["pro"] = "pro_monthly" });
    c.Subscriptions.Keys.Should().BeEquivalentTo("pro_monthly", "ultimate_monthly");
    c.Subscriptions["pro_monthly"].Source.Should().Be(SubscriptionSource.Google);
    c.Subscriptions["pro_monthly"].AutoResumeAt.Should().Be(new DateTime(2027, 2, 22, 0, 0, 0, DateTimeKind.Utc));
    c.Subscriptions["ultimate_monthly"].UnsubscribedAt.Should().Be(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc));
    c.Subscriptions["ultimate_monthly"].TransactionId.Should().Be("2000000000000001");
  }

  [Fact]
  public void Customer_TestStore_CountsOnlyWhenAStoreIsGiven()
  {
    var root = JsonDocument.Parse("""
      {"subscriber":{"entitlements":{},"subscriptions":{
        "pro_monthly":{"store":"test_store","purchase_date":"2026-12-22T00:00:00Z","expires_date":"2027-01-22T00:00:00Z"}}}}
      """).RootElement;

    RevenueCatApi.ParseCustomer(root).Subscriptions.Should().BeEmpty();
    RevenueCatApi.ParseCustomer(root, SubscriptionSource.Apple).Subscriptions["pro_monthly"].Source
      .Should().Be(SubscriptionSource.Apple);
  }

  // --- What the app is told ------------------------------------------------------------------------

  private static readonly DateTime Now = DateTime.UtcNow;

  private static UserSubscriptionPrincipal Row(UserSubscriptionRecord r) =>
    new() { Id = Guid.NewGuid(), CreatedAt = Now, UpdatedAt = Now, Record = r };

  private static UserSubscriptionRecord Rec(SubscriptionSource source, SubscriptionStatus status, int endsInDays,
    bool cancel = false) => new()
  {
    UserId = "u", Source = source, Tier = "pro", Status = status, PeriodStart = Now.AddDays(endsInDays - 30),
    PeriodEnd = Now.AddDays(endsInDays), CancelAtPeriodEnd = cancel
  };

  [Fact]
  public void Res_GoogleAccountHold_IsRetryingOnFree()
  {
    var row = Row(Rec(SubscriptionSource.Google, SubscriptionStatus.Cancelled, -3) with { BillingRetry = true });

    var res = SubscriptionMapper.ToRes("u", row, FakePlanProvider.Default(), null, false, Now);

    res.Tier.Should().Be("free");
    res.State.Should().Be("retrying");
    res.Source.Should().Be("google");
    res.PlanTier.Should().Be("pro");
    res.HasAccess.Should().BeFalse();
  }

  [Fact]
  public void Res_StoreCancelled_ShowsWhenAccessEnds_NotARenewal()
  {
    var row = Row(Rec(SubscriptionSource.Apple, SubscriptionStatus.Active, 12, cancel: true));

    var res = SubscriptionMapper.ToRes("u", row, FakePlanProvider.Default(), null, false, Now);

    res.State.Should().Be("active");
    res.AutoRenew.Should().BeFalse();
    res.RenewsAt.Should().BeNull();
    res.AccessEndsAt.Should().Be(row.Record.PeriodEnd.ToString("O"));
  }

  [Fact]
  public void Res_AskToBuyWithoutAnswer_IsShownAsExpired()
  {
    var open = new SubscriptionCheckoutPrincipal
    {
      Id = Guid.NewGuid(), UserId = "u", CreatedAt = Now.AddHours(-25),
      Record = new SubscriptionCheckoutRecord
      {
        Source = SubscriptionSource.Apple, Tier = "pro", Status = CheckoutStatus.Pending, Until = Now.AddHours(-1)
      }
    };

    var res = SubscriptionMapper.ToRes("u", null, FakePlanProvider.Default(), open, false, Now);

    res.Pending!.Expired.Should().BeTrue();
    res.Pending.Source.Should().Be("apple");
    res.State.Should().Be("none");
  }

  [Fact]
  public void Res_LapsedWebPlan_EndedForBilling()
  {
    var row = Row(Rec(SubscriptionSource.Web, SubscriptionStatus.Cancelled, -20));

    var res = SubscriptionMapper.ToRes("u", row, FakePlanProvider.Default(), null, true, Now);

    res.State.Should().Be("ended");
    res.EndReason.Should().Be(SubscriptionEndReasons.Billing);
    res.SupportRequired.Should().BeTrue();
  }
}
