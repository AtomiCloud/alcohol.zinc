namespace Domain.Subscription;

// The same read-only decision for entitlements, responses and interactive management.
// Null means no effective paid plan; the stored row is never rewritten by this resolver.
public static class EffectiveSubscription
{
  public static UserSubscriptionPrincipal? Resolve(
    UserSubscriptionPrincipal? sub, ISubscriptionPlanProvider plans, DateTime nowUtc)
  {
    if (sub?.Record.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Grace))
      return null;

    var rec = sub.Record;
    if (rec.Tier == SubscriptionService.FreeTier || !plans.GetPlan(rec.Tier).IsSuccess())
      return null;

    // A store plan lasts as long as the store says: its period, or its own billing grace.
    if (rec.Source != SubscriptionSource.Web)
      return nowUtc <= (rec.Status == SubscriptionStatus.Grace ? rec.GraceEndsAt ?? rec.PeriodEnd : rec.PeriodEnd)
        ? sub
        : null;

    if (nowUtc > rec.PeriodEnd)
    {
      if (rec.CancelAtPeriodEnd) return null;

      // Renewal charges NextTier, so its grace window is the one that applies.
      var plan = plans.GetPlan(rec.NextTier ?? rec.Tier);
      if (!plan.IsSuccess() || nowUtc > rec.PeriodEnd.AddDays(plan.Get().GracePeriodDays))
        return null;
    }

    return sub;
  }

  // The source that bills the user now, even without access: a paid plan, a store still retrying a
  // payment, or a paused Google plan. Another source must not start a second payment.
  public static SubscriptionSource? Holder(UserSubscriptionPrincipal? sub, ISubscriptionPlanProvider plans,
    DateTime nowUtc)
  {
    if (sub == null) return null;
    if (Resolve(sub, plans, nowUtc) != null) return sub.Record.Source;
    var rec = sub.Record;
    if (rec.Source == SubscriptionSource.Web) return null;
    return rec.BillingRetry && nowUtc < rec.PeriodEnd + StoreState.MaxRetry || rec.ResumeAt > nowUtc
      ? rec.Source
      : null;
  }
}
