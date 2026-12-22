using App.StartUp.Registry;
using FluentValidation;

namespace App.Modules.Subscription.API.V1;

public class SubscribeReqValidator : AbstractValidator<SubscribeReq>
{
  public SubscribeReqValidator()
  {
    // Only paid tiers can be subscribed to; "free" is reached via cancel.
    RuleFor(x => x.Tier)
      .NotEmpty()
      .Must(t => t is SubscriptionTiers.Pro or SubscriptionTiers.Ultimate)
      .WithMessage($"Tier must be one of: {SubscriptionTiers.Pro}, {SubscriptionTiers.Ultimate}");
  }
}

public class SubscriptionEventQueryValidator : AbstractValidator<SubscriptionEventQuery>
{
  public SubscriptionEventQueryValidator()
  {
    RuleFor(x => x.Limit).InclusiveBetween(1, 50);
    RuleFor(x => x.Skip).GreaterThanOrEqualTo(0);
  }
}

public class KeepHabitsReqValidator : AbstractValidator<KeepHabitsReq>
{
  public KeepHabitsReqValidator()
  {
    RuleFor(x => x.HabitIds).NotNull();
    RuleForEach(x => x.HabitIds).NotEmpty();
  }
}

public class ChangeTierReqValidator : AbstractValidator<ChangeTierReq>
{
  public ChangeTierReqValidator()
  {
    // "free" is allowed here: it means cancel at period end.
    RuleFor(x => x.Tier)
      .NotEmpty()
      .Must(t => t is SubscriptionTiers.Free or SubscriptionTiers.Pro or SubscriptionTiers.Ultimate)
      .WithMessage($"Tier must be one of: {SubscriptionTiers.Free}, {SubscriptionTiers.Pro}, {SubscriptionTiers.Ultimate}");
  }
}

public class CheckoutReqValidator : AbstractValidator<CheckoutReq>
{
  public CheckoutReqValidator()
  {
    RuleFor(x => x.Tier)
      .NotEmpty()
      .Must(t => t is SubscriptionTiers.Pro or SubscriptionTiers.Ultimate)
      .WithMessage($"Tier must be one of: {SubscriptionTiers.Pro}, {SubscriptionTiers.Ultimate}");
    RuleFor(x => x.Platform)
      .Must(p => p is "ios" or "android")
      .WithMessage("Platform must be one of: ios, android");
    RuleFor(x => x.Storefront)
      .Matches(@"^[A-Za-z]{2}\z")
      .When(x => !string.IsNullOrEmpty(x.Storefront))
      .WithMessage("Storefront must be an ISO 3166-1 alpha-2 country code");
  }
}

public class CheckoutUpdateReqValidator : AbstractValidator<CheckoutUpdateReq>
{
  public CheckoutUpdateReqValidator()
  {
    RuleFor(x => x.Result)
      .Must(r => r is "pending" or "closed")
      .WithMessage("Result must be one of: pending, closed");
  }
}
