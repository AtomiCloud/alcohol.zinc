using CSharp_Result;
using Domain.Payment;
using Domain.Protection;
using Domain.Subscription;
using Domain.Vacation;
using NodaMoney;

namespace UnitTest.Subscription;

// Hand-rolled fakes implementing the real Domain.Subscription contracts (no Moq,
// matching the UnitTest/Penalty style) so the management/renewal tests can
// assert the full state-transition matrix.

public sealed class FakeSubscriptionRepository : ISubscriptionRepository
{
  private readonly Dictionary<string, UserSubscriptionPrincipal> _byUser = [];

  public List<string> Calls { get; } = [];
  public List<(Guid Id, string IntentId, string ChargeKey)> SetIntentIdCalls { get; } = [];

  public FakeSubscriptionRepository(params UserSubscriptionPrincipal[] rows)
  {
    foreach (var r in rows) _byUser[r.Record.UserId] = r;
  }

  public UserSubscriptionPrincipal? Row(string userId) => _byUser.GetValueOrDefault(userId);

  private UserSubscriptionPrincipal? ById(Guid id) => _byUser.Values.FirstOrDefault(x => x.Id == id);

  private void Put(UserSubscriptionPrincipal p) => _byUser[p.Record.UserId] = p;

  private Result<Unit> Mutate(Guid id, Func<UserSubscriptionRecord, UserSubscriptionRecord> f)
  {
    var row = this.ById(id);
    if (row == null) return new InvalidOperationException($"UserSubscription {id} not found");
    this.Put(row with { Record = f(row.Record), UpdatedAt = DateTime.UtcNow });
    return new Unit();
  }

  public Task<Result<UserSubscriptionPrincipal?>> GetByUserId(string userId)
  {
    Calls.Add($"GetByUserId({userId})");
    return Task.FromResult<Result<UserSubscriptionPrincipal?>>(this.Row(userId));
  }

  public Task<Result<UserSubscriptionPrincipal>> Upsert(UserSubscriptionRecord record)
  {
    Calls.Add($"Upsert({record.UserId},{record.Tier},{record.Status})");
    var existing = this.Row(record.UserId);
    var p = new UserSubscriptionPrincipal
    {
      Id = existing?.Id ?? Guid.NewGuid(),
      Record = record,
      CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow,
      UpdatedAt = DateTime.UtcNow
    };
    this.Put(p);
    return Task.FromResult<Result<UserSubscriptionPrincipal>>(p);
  }

  public Task<Result<Unit>> SetIntentId(Guid id, string intentId, string chargeKey)
  {
    Calls.Add($"SetIntentId({intentId},{chargeKey})");
    SetIntentIdCalls.Add((id, intentId, chargeKey));
    return Task.FromResult(this.Mutate(id, r => r with
    {
      LastChargeIntentId = intentId,
      LastChargeKey = chargeKey
    }));
  }

  public Task<Result<bool>> Activate(Guid id, string tier, DateTime periodStart, DateTime periodEnd, DateTime nowUtc)
  {
    Calls.Add($"Activate({tier})");
    var row = this.ById(id);
    if (row == null)
      return Task.FromResult<Result<bool>>(new InvalidOperationException($"UserSubscription {id} not found"));
    // Mirror the real repository's lease guard.
    if (row.Record.RenewingUntil is { } lease && lease >= nowUtc)
      return Task.FromResult<Result<bool>>(false);
    this.Put(row with
    {
      Record = row.Record with
      {
        Tier = tier,
        Status = SubscriptionStatus.Active,
        PeriodStart = periodStart,
        PeriodEnd = periodEnd,
        CancelAtPeriodEnd = false,
        NextTier = null,
        KeepHabitIds = null,
        LastChargeIntentId = null,
        LastChargeKey = null
      },
      UpdatedAt = DateTime.UtcNow
    });
    return Task.FromResult<Result<bool>>(true);
  }

  public Task<Result<bool>> RollPeriod(Guid id, string tier, DateTime periodStart, DateTime periodEnd)
  {
    Calls.Add($"RollPeriod({tier})");
    var row = _byUser.Values.FirstOrDefault(x => x.Id == id);
    if (row == null)
      return Task.FromResult<Result<bool>>(new InvalidOperationException($"UserSubscription {id} not found"));
    // Mirror the real repository's stale-roll guard.
    if (row.Record.PeriodEnd != periodStart) return Task.FromResult<Result<bool>>(false);
    this.Put(row with
    {
      Record = row.Record with
      {
        Tier = tier,
        Status = SubscriptionStatus.Active,
        PeriodStart = periodStart,
        PeriodEnd = periodEnd,
        // Preserve a NextTier scheduled mid-renewal (real repo semantics).
        NextTier = row.Record.NextTier == tier ? null : row.Record.NextTier,
        LastChargeIntentId = null,
        LastChargeKey = null
      },
      UpdatedAt = DateTime.UtcNow
    });
    return Task.FromResult<Result<bool>>(true);
  }

  public Task<Result<Unit>> SetCancelAtPeriodEnd(Guid id, bool value)
  {
    Calls.Add($"SetCancelAtPeriodEnd({value})");
    return Task.FromResult(this.Mutate(id, r => r with { CancelAtPeriodEnd = value }));
  }

  public Task<Result<Unit>> SetNextTier(Guid id, string? nextTier)
  {
    Calls.Add($"SetNextTier({nextTier ?? "null"})");
    return Task.FromResult(this.Mutate(id, r => r with { NextTier = nextTier }));
  }

  public Task<Result<Unit>> MarkGrace(Guid id)
  {
    Calls.Add("MarkGrace");
    return Task.FromResult(this.Mutate(id, r => r with { Status = SubscriptionStatus.Grace }));
  }

  public Task<Result<Unit>> SetKeepHabits(Guid id, IReadOnlyList<Guid>? habitIds)
  {
    Calls.Add($"SetKeepHabits({(habitIds == null ? "null" : habitIds.Count.ToString())})");
    return Task.FromResult(this.Mutate(id, r => r with { KeepHabitIds = habitIds }));
  }

  // Another replica cancelled the row after this pass read it.
  public bool CancelledElsewhere { get; set; }

  public Task<Result<bool>> MarkCancelled(Guid id)
  {
    Calls.Add("MarkCancelled");
    // Like the database: an already-Cancelled row is left alone and reported unchanged.
    if (this.ById(id) is not { } row || row.Record.Status == SubscriptionStatus.Cancelled || CancelledElsewhere)
      return Task.FromResult<Result<bool>>(false);
    this.Mutate(id, r => r with
    {
      Status = SubscriptionStatus.Cancelled,
      CancelAtPeriodEnd = false,
      NextTier = null,
      LastChargeIntentId = null,
      LastChargeKey = null
    });
    return Task.FromResult<Result<bool>>(true);
  }

  public Task<Result<bool>> TryClaimRenewal(Guid id, DateTime expectedPeriodEnd, DateTime until, DateTime nowUtc)
  {
    Calls.Add("TryClaimRenewal");
    var row = this.ById(id);
    if (row == null)
      return Task.FromResult<Result<bool>>(new InvalidOperationException($"UserSubscription {id} not found"));
    // Mirror the real repository's guards: expected period + no live lease.
    if (row.Record.PeriodEnd != expectedPeriodEnd
        || (row.Record.RenewingUntil is { } lease && lease >= nowUtc))
      return Task.FromResult<Result<bool>>(false);
    this.Put(row with { Record = row.Record with { RenewingUntil = until } });
    return Task.FromResult<Result<bool>>(true);
  }

  public Task<Result<Unit>> ReleaseRenewal(Guid id, DateTime until)
  {
    Calls.Add("ReleaseRenewal");
    var row = this.ById(id);
    if (row == null)
      return Task.FromResult<Result<Unit>>(new InvalidOperationException($"UserSubscription {id} not found"));
    // Only release our own lease (real repo semantics).
    if (row.Record.RenewingUntil == until)
      this.Put(row with { Record = row.Record with { RenewingUntil = null } });
    return Task.FromResult<Result<Unit>>(new Unit());
  }

  public Task<Result<List<UserSubscriptionPrincipal>>> GetDue(DateTime nowUtc, int batchSize)
  {
    Calls.Add("GetDue");
    var due = _byUser.Values
      .Where(x => x.Record.Status is SubscriptionStatus.Active or SubscriptionStatus.Grace
                  && x.Record.PeriodEnd <= nowUtc)
      .Take(batchSize)
      .ToList();
    return Task.FromResult<Result<List<UserSubscriptionPrincipal>>>(due);
  }


}

public sealed class FakePlanProvider(Dictionary<string, SubscriptionPlan> plans) : ISubscriptionPlanProvider
{
  public static FakePlanProvider Default()
  {
    return new FakePlanProvider(new Dictionary<string, SubscriptionPlan>
    {
      ["free"] = Plan("free", 0m),
      ["pro"] = Plan("pro", 4.99m),
      ["ultimate"] = Plan("ultimate", 7.99m)
    });
  }

  public static SubscriptionPlan Plan(string tier, decimal price, int graceDays = 7)
    => new()
    {
      Tier = tier,
      Price = new Money(price, Currency.FromCode("USD")),
      Caps = new Dictionary<string, int>
      {
        ["ent.habits.max"] = tier switch { "free" => 2, "pro" => 10, _ => int.MaxValue },
        ["ent.skips.monthly"] = tier switch { "free" => 10, "pro" => 20, _ => 60 },
        ["ent.vacation.windows.yearly"] = tier switch { "free" => 0, "pro" => 6, _ => 12 },
        ["ent.freeze.base"] = tier switch { "free" => 0, "pro" => 14, _ => 30 }
      },
      GracePeriodDays = graceDays
    };

  public Result<SubscriptionPlan> GetPlan(string tier)
    => plans.TryGetValue(tier, out var p) ? p : new InvalidSubscriptionTierException(tier);

  // The shipped store products: <tier>_monthly.
  public string? TierForStoreProduct(string productId)
  {
    var tier = productId.Split(':')[0].Replace("_monthly", "");
    return tier != "free" && plans.ContainsKey(tier) ? tier : null;
  }
}


// Records each Reconcile with the user's subscription row as it was at that moment, so a
// test can tell the freeze cut ran after the tier dropped, not before.
public sealed class RecordingFreezeCapService(FakeSubscriptionRepository repo) : IFreezeCapService
{
  public List<(string UserId, UserSubscriptionRecord? RowAtCall)> Calls { get; } = [];
  public Exception? Fails { get; set; }

  public Task<Result<FreezeBalance>> Reconcile(string userId)
  {
    this.Calls.Add((userId, repo.Row(userId)?.Record));
    if (this.Fails is not null) return Task.FromResult<Result<FreezeBalance>>(this.Fails);
    return Task.FromResult<Result<FreezeBalance>>(new FreezeBalance(0, 0));
  }

  public List<(string UserId, UserSubscriptionRecord? RowAtCall)> PurchaseCalls { get; } = [];

  public Task<Result<FreezeBalance>> OnPaidPurchase(string userId)
  {
    this.PurchaseCalls.Add((userId, repo.Row(userId)?.Record));
    if (this.Fails is not null) return Task.FromResult<Result<FreezeBalance>>(this.Fails);
    return Task.FromResult<Result<FreezeBalance>>(new FreezeBalance(0, 0));
  }

  public Task<Result<bool>> Spend(string userId, DateOnly date) => throw new NotImplementedException();
  public Task<Result<FreezeRunResult>> EvaluateWeeks(string userId, int maxWeeks) => throw new NotImplementedException();
  public Task<Result<bool>> PolicyActive() => Task.FromResult<Result<bool>>(false);
}

// Records CancelUnstarted calls with the subscription row as it was at the call.
public sealed class RecordingVacationService(FakeSubscriptionRepository repo) : IVacationService
{
  public List<(string UserId, UserSubscriptionRecord? RowAtCall)> CancelCalls { get; } = [];

  public Task<Result<int>> CancelUnstarted(string userId)
  {
    this.CancelCalls.Add((userId, repo.Row(userId)?.Record));
    return Task.FromResult<Result<int>>(0);
  }

  public Task<Result<VacationPrincipal>> Create(string userId, VacationRecord record) => throw new NotImplementedException();
  public Task<Result<List<VacationPrincipal>>> Search(VacationSearch search) => throw new NotImplementedException();
  public Task<Result<Unit?>> Delete(string userId, Guid vacationId) => throw new NotImplementedException();
  public Task<Result<VacationPrincipal?>> EndToday(string userId, Guid vacationId) => throw new NotImplementedException();
}

// Keeps the recorded subscription events in memory, in order.
public sealed class RecordingSubscriptionEventRepository : ISubscriptionEventRepository
{
  public List<(string UserId, SubscriptionEventRecord Record)> Events { get; } = [];

  public Task<Result<SubscriptionEventPrincipal>> Create(string userId, SubscriptionEventRecord record)
  {
    this.Events.Add((userId, record));
    return Task.FromResult<Result<SubscriptionEventPrincipal>>(
      new SubscriptionEventPrincipal { Id = Guid.NewGuid(), UserId = userId, Record = record });
  }

  public Task<Result<List<SubscriptionEventPrincipal>>> Search(SubscriptionEventSearch search)
    => throw new NotImplementedException();
}

// Records FitToPlan calls with the subscription row as it was at the call.
public sealed class RecordingHabitPauseService(FakeSubscriptionRepository repo) : Domain.Habit.IHabitPauseService
{
  public List<(string UserId, UserSubscriptionRecord? RowAtCall)> FitCalls { get; } = [];

  public Task<Result<int>> FitToPlan(string userId, DateTime? nowUtc = null)
  {
    this.FitCalls.Add((userId, repo.Row(userId)?.Record));
    return Task.FromResult<Result<int>>(0);
  }

  public Task<Result<Domain.Habit.DowngradePreview>> Preview(string userId, string tier) => throw new NotImplementedException();
  public Task<Result<List<Guid>>> SaveKeep(string userId, IReadOnlyList<Guid> habitIds) => throw new NotImplementedException();
  public Task<Result<Domain.Habit.HabitPrincipal?>> Pause(string userId, Guid habitId, DateTime? nowUtc = null) => throw new NotImplementedException();
  public Task<Result<Domain.Habit.HabitPrincipal?>> Resume(string userId, Guid habitId) => throw new NotImplementedException();
}

// Payment fake tailored to the subscription flows: implements
// HasPaymentConsentAsync + ChargeStoredConsentAsync (the penalty fake throws on
// the former). Same static factory style as UnitTest/Penalty/Fakes.cs.
public sealed class FakeSubscriptionPaymentService : IPaymentService
{
  private readonly Func<string, Money, string, Result<PaymentIntentResult>> _charge;
  private readonly string? _emitIntentId;

  public bool HasConsent { get; init; } = true;

  private FakeSubscriptionPaymentService(
    Func<string, Money, string, Result<PaymentIntentResult>> charge, string? emitIntentId = null)
  {
    _charge = charge;
    _emitIntentId = emitIntentId;
  }

  public List<(string UserId, Money Amount, string Description, string? IdempotencyKey, string? ExistingIntentId, ConsentPurpose Purpose)>
    ChargeCalls { get; } = [];

  public List<ConsentPurpose> HasConsentCalls { get; } = [];

  public static FakeSubscriptionPaymentService Succeeds(string intentId)
    => WithStatus(intentId, "SUCCEEDED");

  public static FakeSubscriptionPaymentService WithStatus(string intentId, string status)
    => new((_, amount, _) => new PaymentIntentResult
    {
      Id = intentId,
      Status = status,
      Amount = amount.Amount,
      Currency = amount.Currency.Code,
      CustomerId = "cus_fake",
      MerchantOrderId = "mo_fake"
    });

  public static FakeSubscriptionPaymentService Fails(Exception ex)
    => new((_, _, _) => ex);

  // Simulates: intent created (emits intentId via onIntentCreated), then confirm failed.
  public static FakeSubscriptionPaymentService CreatesThenFails(string intentId, Exception ex)
    => new((_, _, _) => ex, emitIntentId: intentId);

  public static FakeSubscriptionPaymentService NoConsent()
    => new((_, _, _) => new Exception("should not be charged")) { HasConsent = false };

  public Task<Result<bool>> HasPaymentConsentAsync(string userId, ConsentPurpose purpose = ConsentPurpose.Penalty)
  {
    HasConsentCalls.Add(purpose);
    return Task.FromResult<Result<bool>>(this.HasConsent);
  }

  public Task<Result<PaymentIntentResult>> RetrievePaymentIntentAsync(string paymentIntentId)
    => throw new NotImplementedException();

  public async Task<Result<PaymentIntentResult>> ChargeStoredConsentAsync(
    string userId, Money amount, string description,
    string? idempotencyKey = null, string? existingIntentId = null,
    Func<string, Task>? onIntentCreated = null,
    ConsentPurpose purpose = ConsentPurpose.Penalty,
    Func<Task>? beforeConfirm = null)
  {
    ChargeCalls.Add((userId, amount, description, idempotencyKey, existingIntentId, purpose));
    if (_emitIntentId != null && onIntentCreated != null)
      await onIntentCreated(_emitIntentId);
    return _charge(userId, amount, description);
  }

  // --- Unused members of the contract (subscription flows never invoke these) ---
  public Task<Result<PaymentCustomerPrincipal>> CreateCustomerAsync(string userId)
    => throw new NotImplementedException();

  public Task<Result<ClientSecretResult>> GenerateClientSecretAsync(string userId)
    => throw new NotImplementedException();

  public Task<Result<PaymentConsentUpdate?>> UpdatePaymentConsentAsync(
    string airwallexCustomerId, string? paymentConsentId, PaymentConsentStatus? consentStatus, ConsentPurpose purpose)
    => throw new NotImplementedException();

  public Task<Result<PaymentConsentStatusResult>> GetPaymentConsentAsync(string userId, ConsentPurpose purpose = ConsentPurpose.Penalty)
    => throw new NotImplementedException();

  public Task<Result<Unit>> DisablePaymentConsentAsync(string userId, ConsentPurpose purpose = ConsentPurpose.Penalty)
    => throw new NotImplementedException();

  public Task<Result<Unit>> DisableAllPaymentConsentsAsync(string userId)
    => throw new NotImplementedException();

  public Task<Result<PaymentIntentResult>> CreatePaymentIntentAsync(string userId, CreatePaymentIntentRequest request)
    => throw new NotImplementedException();

  public Task<Result<PaymentIntentResult>> ConfirmPaymentIntentAsync(string userId, string intentId, ConfirmPaymentIntentRequest request)
    => throw new NotImplementedException();

  public Task<Result<IEnumerable<PaymentCustomerPrincipal>>> SearchCustomers(PaymentCustomerSearch search)
    => throw new NotImplementedException();

  public Task<Result<PaymentCustomer?>> GetCustomerByUserId(string userId)
    => throw new NotImplementedException();

  public Task<Result<PaymentCustomer?>> GetCustomerById(Guid id)
    => throw new NotImplementedException();

  public Task<Result<Unit>> CompletePaymentAsync(Guid requestId, PaymentRecord record)
    => throw new NotImplementedException();

  public Task<Result<Unit>> UpdatePaymentStatusAsync(Guid requestId, PaymentRecord record)
    => throw new NotImplementedException();
}

public sealed class FakeCheckoutRepository : ISubscriptionCheckoutRepository
{
  public List<SubscriptionCheckoutPrincipal> Rows { get; } = [];

  public Task<Result<SubscriptionCheckoutPrincipal>> Create(string userId, SubscriptionCheckoutRecord record)
  {
    var p = new SubscriptionCheckoutPrincipal
    {
      Id = Guid.NewGuid(), UserId = userId, Record = record, CreatedAt = DateTime.UtcNow.AddTicks(this.Rows.Count)
    };
    this.Rows.Add(p);
    return Task.FromResult<Result<SubscriptionCheckoutPrincipal>>(p);
  }

  public Task<Result<SubscriptionCheckoutPrincipal?>> Get(Guid id) =>
    Task.FromResult<Result<SubscriptionCheckoutPrincipal?>>(this.Rows.FirstOrDefault(x => x.Id == id));

  public Task<Result<SubscriptionCheckoutPrincipal>> Update(Guid id, SubscriptionCheckoutRecord record)
  {
    var i = this.Rows.FindIndex(x => x.Id == id);
    this.Rows[i] = this.Rows[i] with { Record = record };
    return Task.FromResult<Result<SubscriptionCheckoutPrincipal>>(this.Rows[i]);
  }

  public Task<Result<SubscriptionCheckoutPrincipal?>> GetOpen(string userId) =>
    Task.FromResult<Result<SubscriptionCheckoutPrincipal?>>(this.Rows
      .Where(x => x.UserId == userId && x.Record.Status is CheckoutStatus.Started or CheckoutStatus.Pending)
      .OrderByDescending(x => x.CreatedAt).FirstOrDefault());

  public Task<Result<Unit>> CompleteOpen(string userId)
  {
    for (var i = 0; i < this.Rows.Count; i++)
      if (this.Rows[i].UserId == userId && this.Rows[i].Record.Status is CheckoutStatus.Started or CheckoutStatus.Pending)
        this.Rows[i] = this.Rows[i] with { Record = this.Rows[i].Record with { Status = CheckoutStatus.Completed } };
    return Task.FromResult<Result<Unit>>(new Unit());
  }
}

public sealed class FakeConflictRepository : ISubscriptionConflictRepository
{
  public List<(string UserId, SubscriptionConflictRecord Record)> Rows { get; } = [];

  public Task<Result<bool>> Create(string userId, SubscriptionConflictRecord record)
  {
    if (this.Rows.Any(r => r.Record.Source == record.Source && r.Record.TransactionId == record.TransactionId))
      return Task.FromResult<Result<bool>>(false);
    this.Rows.Add((userId, record));
    return Task.FromResult<Result<bool>>(true);
  }

  public Task<Result<bool>> HasOpen(string userId) =>
    Task.FromResult<Result<bool>>(this.Rows.Any(r => r.UserId == userId && !r.Record.Resolved));
}

// RevenueCat as a test sets it: one customer per user, changed between calls.
public sealed class FakeStoreCustomerApi : IStoreCustomerApi
{
  public Dictionary<string, StoreCustomer> Customers { get; } = [];

  public bool Enabled => true;

  // On, every subscription is a Test Store purchase: it takes the store zinc asks for.
  public bool TestStore { get; set; }

  public Task<Result<StoreCustomer>> Get(string userId, SubscriptionSource testStoreAs)
  {
    var c = this.Customers.GetValueOrDefault(userId) ?? Empty;
    if (this.TestStore)
      c = c with { Subscriptions = c.Subscriptions.ToDictionary(kv => kv.Key, kv => kv.Value with { Source = testStoreAs }) };
    return Task.FromResult<Result<StoreCustomer>>(c);
  }

  public static readonly StoreCustomer Empty = new()
  {
    Entitlements = new Dictionary<string, string>(), Subscriptions = new Dictionary<string, StoreSubscription>()
  };

  // One store subscription granting tier through <tier>_monthly.
  public static StoreCustomer One(string tier, StoreSubscription sub) => new()
  {
    Entitlements = new Dictionary<string, string> { [tier] = sub.ProductId },
    Subscriptions = new Dictionary<string, StoreSubscription> { [sub.ProductId] = sub }
  };
}

public sealed class FakeStoreBillingPolicy : IStoreBillingPolicy
{
  public TimeSpan Reservation => TimeSpan.FromMinutes(30);

  public TimeSpan PendingWait(SubscriptionSource source) =>
    source == SubscriptionSource.Apple ? TimeSpan.FromHours(24) : TimeSpan.FromDays(7);
}
