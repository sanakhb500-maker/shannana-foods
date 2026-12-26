using Erp.Application.Integration;
using FluentValidation;

namespace Erp.Application.Validators;

/// <summary>
/// An order from the website. The limits match what the website itself accepts, so a valid website order is never refused here;
/// anything else is a bug or tampering and is rejected without storing anything.
/// </summary>
public class IncomingOrderInputValidator : AbstractValidator<IncomingOrderInput>
{
    public const int MaxLines = 50;
    public const int MaxQuantity = 1_000_000;

    public IncomingOrderInputValidator()
    {
        RuleFor(x => x.ExternalId).NotEmpty();
        RuleFor(x => x.ExternalReference).NotEmpty().MaximumLength(30);
        RuleFor(x => x.SubmittedAt).NotNull();
        RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Phone).NotEmpty().MaximumLength(30);
        RuleFor(x => x.BusinessName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.City).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Area).MaximumLength(100);
        RuleFor(x => x.Address).MaximumLength(300);
        RuleFor(x => x.Email).MaximumLength(254);
        RuleFor(x => x.WhatsApp).MaximumLength(30);
        RuleFor(x => x.CustomerNote).MaximumLength(2000);

        RuleFor(x => x.Lines).NotEmpty().WithMessage("At least one line is required.");
        RuleFor(x => x.Lines!.Count).LessThanOrEqualTo(MaxLines).When(x => x.Lines is not null).OverridePropertyName("Lines");
        RuleFor(x => x.Lines).Must(l => l!.Where(i => i?.ProductId is not null).Select(i => i!.ProductId).Distinct().Count() == l!.Count(i => i?.ProductId is not null))
            .When(x => x.Lines is not null).WithMessage("A product may appear only once per order.");
        RuleForEach(x => x.Lines).NotNull().ChildRules(l =>
        {
            l.RuleFor(i => i.ProductId).GreaterThan(0).When(i => i.ProductId is not null);
            l.RuleFor(i => i.ProductSlug).NotEmpty().MaximumLength(150);
            l.RuleFor(i => i.ProductName).NotEmpty().MaximumLength(150);
            l.RuleFor(i => i.ProductNameEn).MaximumLength(150);
            l.RuleFor(i => i.CartonQuantity).InclusiveBetween(0, MaxQuantity);
            l.RuleFor(i => i.UnitQuantity).InclusiveBetween(0, MaxQuantity);
            l.RuleFor(i => i.UnitsPerCarton).GreaterThan(0).When(i => i.UnitsPerCarton is not null);
            l.RuleFor(i => i.UnitsPerCarton).NotNull().When(i => i.CartonQuantity > 0)
                .WithMessage("Units per carton is required when cartons are ordered.");
            l.RuleFor(i => i.TotalUnits).GreaterThan(0);
            l.RuleFor(i => i.TotalUnits)
                .Must((i, total) => total == (long)i.CartonQuantity * (i.UnitsPerCarton ?? 0) + i.UnitQuantity)
                .When(i => i.CartonQuantity == 0 || i.UnitsPerCarton is not null)
                .WithMessage("Total units must equal cartons times units per carton plus single units.");
        });
    }
}
