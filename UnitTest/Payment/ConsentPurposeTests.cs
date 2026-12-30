using System.Security.Claims;
using System.Text.Json;
using App.Modules.Payment.API.V1;
using CSharp_Result;
using Domain.Exceptions;
using Domain.Payment;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NodaMoney;

namespace UnitTest.Payment;

// Purpose-scoped consents: penalty charges ride the unscheduled-MIT consent,
// subscription charges the recurring-MIT one. A charge must only ever confirm
// against ITS purpose's consent, and must refuse when that consent is absent —
// even if the other purpose's consent exists.
public class ConsentPurposeTests
{
  private const string UserId = "u1";

  private static PaymentCustomer Customer(string? penaltyConsent, string? subscriptionConsent) => new()
  {
    Principal = new PaymentCustomerPrincipal
    {
      Id = Guid.NewGuid(),
      CreatedAt = DateTime.UtcNow,
      UpdatedAt = DateTime.UtcNow,
      Record = new PaymentCustomerRecord
      {
        UserId = UserId,
        AirwallexCustomerId = "cus_1",
        Consents = Consents(penaltyConsent, subscriptionConsent)
      }
    }
  };

  private static Dictionary<ConsentPurpose, StoredPaymentConsent> Consents(
    string? penaltyConsent, string? subscriptionConsent)
  {
    var d = new Dictionary<ConsentPurpose, StoredPaymentConsent>();
    if (penaltyConsent != null)
      d[ConsentPurpose.Penalty] = new StoredPaymentConsent { ConsentId = penaltyConsent, Status = PaymentConsentStatus.Verified };
    if (subscriptionConsent != null)
      d[ConsentPurpose.Subscription] = new StoredPaymentConsent { ConsentId = subscriptionConsent, Status = PaymentConsentStatus.Verified };
    return d;
  }

  private static PaymentIntentResult Intent(string id, string status) => new()
  {
    Id = id,
    Status = status,
    Amount = 5m,
    Currency = "USD",
    CustomerId = "cus_1",
    MerchantOrderId = "mo_1"
  };

  // Gateway that records which consent id each confirm used.
  private sealed class RecordingGateway : IPaymentGateway
  {
    public List<string> ConfirmedConsentIds { get; } = [];

    public Task<Result<PaymentIntentResult>> CreatePaymentIntentAsync(CreatePaymentIntentRequest request)
      => Task.FromResult<Result<PaymentIntentResult>>(Intent("int_1", "REQUIRES_CUSTOMER_ACTION"));

    public Task<Result<PaymentIntentResult>> ConfirmPaymentIntentAsync(string paymentIntentId, string paymentConsentId, string customerId,
      Func<Task>? beforeSend = null, string? afterAttemptId = null)
    {
      ConfirmedConsentIds.Add(paymentConsentId);
      return Task.FromResult<Result<PaymentIntentResult>>(Intent(paymentIntentId, "SUCCEEDED"));
    }

    public Task<Result<PaymentIntentResult>> RetrievePaymentIntentAsync(string paymentIntentId)
      => Task.FromResult<Result<PaymentIntentResult>>(Intent(paymentIntentId, "REQUIRES_CUSTOMER_ACTION"));

    public List<string> DisabledConsentIds { get; } = [];
    public string? FailDisableFor { get; set; }

    public Task<Result<Unit>> DisablePaymentConsentAsync(string paymentConsentId)
    {
      if (paymentConsentId == FailDisableFor)
        return Task.FromResult<Result<Unit>>(new Exception($"gateway failed disabling {paymentConsentId}"));
      DisabledConsentIds.Add(paymentConsentId);
      return Task.FromResult<Result<Unit>>(new Unit());
    }

    public Task<Result<string?>> GetCustomerIdByMerchantIdAsync(string merchantCustomerId) => throw new NotImplementedException();
    public Task<Result<string>> CreateCustomerAsync(string merchantCustomerId) => throw new NotImplementedException();
    public Task<Result<string>> GenerateClientSecretAsync(string customerId) => throw new NotImplementedException();
    public Task<Result<PaymentConsentInfo[]>> GetVerifiedPaymentConsentsAsync(string customerId) => throw new NotImplementedException();
  }

  private sealed class FakeRepo(PaymentCustomer? customer, Exception? readError = null) : IPaymentCustomerRepository
  {
    public Task<Result<PaymentCustomer?>> GetByUserId(string userId)
      => Task.FromResult(readError != null ? (Result<PaymentCustomer?>)readError : (Result<PaymentCustomer?>)customer);

    public Task<Result<PaymentCustomer?>> GetById(Guid id) => throw new NotImplementedException();
    public Task<Result<IEnumerable<PaymentCustomerPrincipal>>> Search(PaymentCustomerSearch search) => throw new NotImplementedException();
    public Task<Result<PaymentCustomerPrincipal>> Create(string userId, string airwallexCustomerId) => throw new NotImplementedException();
    public List<ConsentPurpose> DisabledPurposes { get; } = [];

    public Task<Result<PaymentConsentUpdate?>> UpdatePaymentConsentByAirwallexCustomerId(
      string airwallexCustomerId, string? paymentConsentId, PaymentConsentStatus? consentStatus, ConsentPurpose purpose) => throw new NotImplementedException();

    public Task<Result<PaymentCustomerPrincipal?>> DisablePaymentConsentAsync(string userId, ConsentPurpose purpose, string expectedConsentId)
    {
      DisabledPurposes.Add(purpose);
      return Task.FromResult<Result<PaymentCustomerPrincipal?>>(customer!.Principal);
    }
  }

  private static PaymentService Svc(PaymentCustomer? customer, RecordingGateway gateway)
    => new(new FakeRepo(customer), gateway);

  // LT-20: a fresh user has no payment customer yet. The status read reports "no consent"
  // instead of failing, so the app shows Add card. Create, client-secret and the gateway
  // fakes throw when called, so a provisioning read fails here too.
  [Theory]
  [InlineData(ConsentPurpose.Penalty)]
  [InlineData(ConsentPurpose.Subscription)]
  public async Task ConsentStatus_MissingCustomer_ReturnsFalseNullNull(ConsentPurpose purpose)
  {
    var gateway = new RecordingGateway();

    var res = await Svc(null, gateway).GetPaymentConsentAsync(UserId, purpose);

    res.IsSuccess().Should().BeTrue();
    res.Get().Should().Be(new PaymentConsentStatusResult { HasPaymentConsent = false, ConsentId = null, Status = null });
    gateway.ConfirmedConsentIds.Should().BeEmpty();
    gateway.DisabledConsentIds.Should().BeEmpty();
  }

  [Fact]
  public async Task ConsentStatus_RepositoryError_IsNotReportedAsNoConsent()
  {
    var svc = new PaymentService(new FakeRepo(null, new InvalidOperationException("db down")), new RecordingGateway());

    var res = await svc.GetPaymentConsentAsync(UserId, ConsentPurpose.Penalty);

    res.IsSuccess().Should().BeFalse();
    res.FailureOrDefault().Should().BeOfType<InvalidOperationException>();
  }

  [Theory]
  [InlineData(ConsentPurpose.Penalty, "cst_pen", null, true, "cst_pen")]
  [InlineData(ConsentPurpose.Subscription, "cst_pen", null, false, null)]
  [InlineData(ConsentPurpose.Penalty, null, "cst_sub", false, null)]
  [InlineData(ConsentPurpose.Subscription, null, "cst_sub", true, "cst_sub")]
  public async Task ConsentStatus_ExistingCustomer_OnlyItsOwnPurposeCounts(
    ConsentPurpose purpose, string? penalty, string? subscription, bool expected, string? expectedId)
  {
    var res = await Svc(Customer(penalty, subscription), new RecordingGateway()).GetPaymentConsentAsync(UserId, purpose);

    res.Get().HasPaymentConsent.Should().Be(expected);
    res.Get().ConsentId.Should().Be(expectedId);
  }

  private static PaymentController Controller(PaymentCustomer? customer, string signedIn)
    => new(new PaymentService(new FakeRepo(customer), new RecordingGateway()), null!, null!, null!, null!, null!, null!, null!)
    {
      ControllerContext = new ControllerContext
      {
        HttpContext = new DefaultHttpContext
        {
          User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, signedIn)], "test"))
        }
      }
    };

  [Theory]
  [InlineData(null)]
  [InlineData("subscription")]
  public async Task HTTP_ConsentStatus_FreshAuthenticatedUser_Is200WithExistingShape(string? purpose)
  {
    var result = await Controller(null, UserId).GetPaymentConsent(UserId, purpose);

    var ok = result.Result.Should().BeOfType<OkObjectResult>().Subject;
    var json = JsonSerializer.SerializeToElement(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("hasPaymentConsent", "consentId", "status");
    json.GetProperty("hasPaymentConsent").GetBoolean().Should().BeFalse();
    json.GetProperty("consentId").ValueKind.Should().Be(JsonValueKind.Null);
    json.GetProperty("status").ValueKind.Should().Be(JsonValueKind.Null);
  }

  [Theory]
  [InlineData("someone-else", null, 403)]
  [InlineData(UserId, "bogus", 400)]
  public async Task HTTP_ConsentStatus_GuardAndPurposeFailuresUnchanged(string signedIn, string? purpose, int code)
  {
    var result = await Controller(null, signedIn).GetPaymentConsent(UserId, purpose);

    result.Result.Should().BeAssignableTo<StatusCodeResult>().Which.StatusCode.Should().Be(code);
  }

  [Fact]
  public async Task Disable_MissingCustomer_StillFails()
  {
    var res = await Svc(null, new RecordingGateway()).DisablePaymentConsentAsync(UserId, ConsentPurpose.Penalty);

    res.FailureOrDefault().Should().BeOfType<NotFoundException>();
  }

  [Fact]
  public async Task Charge_SubscriptionPurpose_ConfirmsWithSubscriptionConsent()
  {
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: "cst_pen", subscriptionConsent: "cst_sub"), gateway);

    var res = await svc.ChargeStoredConsentAsync(
      UserId, new Money(5m, Currency.FromCode("USD")), "sub fee",
      purpose: ConsentPurpose.Subscription);

    res.IsSuccess().Should().BeTrue();
    gateway.ConfirmedConsentIds.Should().ContainSingle().Which.Should().Be("cst_sub");
  }

  [Fact]
  public async Task Charge_DefaultPurpose_ConfirmsWithPenaltyConsent()
  {
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: "cst_pen", subscriptionConsent: "cst_sub"), gateway);

    var res = await svc.ChargeStoredConsentAsync(
      UserId, new Money(5m, Currency.FromCode("USD")), "penalty");

    res.IsSuccess().Should().BeTrue();
    gateway.ConfirmedConsentIds.Should().ContainSingle().Which.Should().Be("cst_pen");
  }

  [Fact]
  public async Task Charge_SubscriptionPurpose_WithOnlyPenaltyConsent_Refuses()
  {
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: "cst_pen", subscriptionConsent: null), gateway);

    var res = await svc.ChargeStoredConsentAsync(
      UserId, new Money(5m, Currency.FromCode("USD")), "sub fee",
      purpose: ConsentPurpose.Subscription);

    res.IsSuccess().Should().BeFalse();
    res.FailureOrDefault().Should().BeOfType<NotFoundException>(
      "the penalty consent must never be able to pay for a subscription");
    gateway.ConfirmedConsentIds.Should().BeEmpty();
  }

  [Fact]
  public async Task Charge_PenaltyPurpose_WithOnlySubscriptionConsent_Refuses()
  {
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: null, subscriptionConsent: "cst_sub"), gateway);

    var res = await svc.ChargeStoredConsentAsync(
      UserId, new Money(5m, Currency.FromCode("USD")), "penalty");

    res.IsSuccess().Should().BeFalse();
    res.FailureOrDefault().Should().BeOfType<NotFoundException>();
    gateway.ConfirmedConsentIds.Should().BeEmpty();
  }

  [Fact]
  public async Task DisableAll_RevokesBothPurposes()
  {
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: "cst_pen", subscriptionConsent: "cst_sub"), gateway);

    var res = await svc.DisableAllPaymentConsentsAsync(UserId);

    res.IsSuccess().Should().BeTrue();
    gateway.DisabledConsentIds.Should().BeEquivalentTo("cst_pen", "cst_sub");
  }

  [Fact]
  public async Task DisableAll_SkipsMissingConsents()
  {
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: null, subscriptionConsent: "cst_sub"), gateway);

    var res = await svc.DisableAllPaymentConsentsAsync(UserId);

    res.IsSuccess().Should().BeTrue();
    gateway.DisabledConsentIds.Should().BeEquivalentTo("cst_sub");
  }

  [Fact]
  public async Task DisableAll_PenaltyFailure_StillRevokesSubscription()
  {
    // Aborting on the first failure would orphan the other mandate at Airwallex
    // forever (the stored id is purged right after during account deletion).
    var gateway = new RecordingGateway { FailDisableFor = "cst_pen" };
    var svc = Svc(Customer(penaltyConsent: "cst_pen", subscriptionConsent: "cst_sub"), gateway);

    var res = await svc.DisableAllPaymentConsentsAsync(UserId);

    res.IsSuccess().Should().BeFalse("the failure must still be surfaced after all attempts");
    gateway.DisabledConsentIds.Should().BeEquivalentTo("cst_sub");
  }

  [Fact]
  public async Task Charge_ReconcileBranch_ConfirmsWithSubscriptionConsent()
  {
    // The existingIntentId retry path must also use the purpose's consent.
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: "cst_pen", subscriptionConsent: "cst_sub"), gateway);

    var res = await svc.ChargeStoredConsentAsync(
      UserId, new Money(5m, Currency.FromCode("USD")), "sub renewal",
      existingIntentId: "int_prev",
      purpose: ConsentPurpose.Subscription);

    res.IsSuccess().Should().BeTrue();
    gateway.ConfirmedConsentIds.Should().ContainSingle().Which.Should().Be("cst_sub");
  }

  [Fact]
  public async Task HasPaymentConsent_IsPurposeScoped()
  {
    var gateway = new RecordingGateway();
    var svc = Svc(Customer(penaltyConsent: "cst_pen", subscriptionConsent: null), gateway);

    ((bool)await svc.HasPaymentConsentAsync(UserId)).Should().BeTrue();
    ((bool)await svc.HasPaymentConsentAsync(UserId, ConsentPurpose.Subscription)).Should().BeFalse();
  }
}
