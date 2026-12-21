using System.Globalization;
using App.Modules.Habit.API.V1;
using App.StartUp.Options;
using App.Utility;
using Domain.Circle;
using FluentValidation;
using Microsoft.Extensions.Options;

namespace App.Modules.Challenge.API.V1;

public class ChallengeHabitReqValidator : AbstractValidator<ChallengeHabitReq>
{
  public ChallengeHabitReqValidator(IOptionsMonitor<HabitOption> options)
  {
    RuleFor(x => x.Timezone).NotEmpty().TimezoneValid();
    RuleFor(x => x.HabitTime).NullableTimeValid();
    RuleFor(x => x.NotificationTime).NullableTimeValid();
    RuleFor(x => x.Stake).StakeValid(options);
    RuleFor(x => x.CharityId)
      .Must(id => id is { } g && g != Guid.Empty)
      .When(x => HabitReqRules.HasMoneyStake(x.Stake))
      .WithMessage("A habit with a stake needs a charity.");
  }
}

public class CreateCircleReqValidator : AbstractValidator<CreateCircleReq>
{
  public CreateCircleReqValidator()
  {
    RuleFor(x => x.Name).NotEmpty().MaximumLength(CircleRules.NameMaxLength)
      .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name must not be blank.");
    RuleFor(x => x.InviteUserIds).Must(ids => ids == null || ids.Count < CircleRules.MaxMembers)
      .WithMessage($"A circle holds up to {CircleRules.MaxMembers} people.");
  }
}

public class UpdateCircleReqValidator : AbstractValidator<UpdateCircleReq>
{
  public UpdateCircleReqValidator()
  {
    RuleFor(x => x.Name).NotEmpty().MaximumLength(CircleRules.NameMaxLength)
      .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Name must not be blank.");
  }
}

public class JoinReqValidator : AbstractValidator<JoinReq>
{
  public JoinReqValidator(IOptionsMonitor<HabitOption> options)
  {
    RuleFor(x => x).Must(x => (x.InviteId == null) != string.IsNullOrWhiteSpace(x.Code))
      .WithMessage("Give exactly one of inviteId or code.");
    RuleFor(x => x.Challenge!.Habit).NotNull().SetValidator(new ChallengeHabitReqValidator(options))
      .When(x => x.Challenge != null);
  }
}

public class CreateChallengeReqValidator : AbstractValidator<CreateChallengeReq>
{
  public CreateChallengeReqValidator(IOptionsMonitor<HabitOption> options)
  {
    RuleFor(x => x.Task).NotEmpty().MaximumLength(256);
    RuleFor(x => x.DaysOfWeek).NotEmpty().DaysOfWeekValid();
    RuleFor(x => x.StartDate).Must(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture,
      DateTimeStyles.None, out _)).WithMessage("StartDate must be yyyy-MM-dd.");
    RuleFor(x => x.Weeks).Must(w => w is 1 or 2 or 4 or 8).WithMessage("Weeks must be 1, 2, 4 or 8.");
    RuleFor(x => x.TeamUserIds).NotEmpty().WithMessage("Choose at least 1 other person.")
      .Must(ids => ids.Count < CircleRules.MaxMembers).WithMessage("A team holds up to 10 people.");
    RuleFor(x => x.Habit).NotNull().SetValidator(new ChallengeHabitReqValidator(options));
  }
}

public class JoinChallengeReqValidator : AbstractValidator<JoinChallengeReq>
{
  public JoinChallengeReqValidator(IOptionsMonitor<HabitOption> options)
  {
    RuleFor(x => x.Habit).NotNull().SetValidator(new ChallengeHabitReqValidator(options));
  }
}
