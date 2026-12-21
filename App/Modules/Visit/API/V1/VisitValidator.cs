using App.Utility;
using FluentValidation;

namespace App.Modules.Visit.API.V1;

public class RecordVisitReqValidator : AbstractValidator<RecordVisitReq>
{
  public RecordVisitReqValidator()
  {
    RuleFor(x => x.Date).NotEmpty().DateValid();
  }
}
