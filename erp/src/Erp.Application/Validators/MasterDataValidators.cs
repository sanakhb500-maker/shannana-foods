using Erp.Domain.Entities;
using FluentValidation;

namespace Erp.Application.Validators;

internal static class Rules
{
    public static IRuleBuilderOptions<T, string> Code<T>(this IRuleBuilder<T, string> r) =>
        r.NotEmpty().MaximumLength(30).Matches("^[A-Za-z0-9._-]+$").WithMessage("Code may contain letters, digits, '.', '_' and '-' only.");
    public static IRuleBuilderOptions<T, string> Name<T>(this IRuleBuilder<T, string> r) =>
        r.NotEmpty().MaximumLength(200);
}

public class CurrencyValidator : AbstractValidator<Currency>
{
    public CurrencyValidator()
    {
        RuleFor(x => x.Code).NotEmpty().Length(3).Matches("^[A-Za-z]{3}$");
        RuleFor(x => x.NameAr).Name();
        RuleFor(x => x.NameEn).Name();
        RuleFor(x => x.Symbol).NotEmpty().MaximumLength(8);
    }
}

public class ExchangeRateValidator : AbstractValidator<ExchangeRate>
{
    public ExchangeRateValidator()
    {
        RuleFor(x => x.CurrencyId).GreaterThan(0);
        RuleFor(x => x.Rate).GreaterThan(0);
        RuleFor(x => x.Date).NotEqual(default(DateOnly));
    }
}

public class UnitValidator : AbstractValidator<Unit>
{
    public UnitValidator() { RuleFor(x => x.Code).Code(); RuleFor(x => x.NameAr).Name(); RuleFor(x => x.NameEn).Name(); }
}

public class ItemCategoryValidator : AbstractValidator<ItemCategory>
{
    public ItemCategoryValidator() { RuleFor(x => x.NameAr).Name(); RuleFor(x => x.NameEn).Name(); }
}

public class ItemValidator : AbstractValidator<Item>
{
    public ItemValidator()
    {
        RuleFor(x => x.Code).Code();
        RuleFor(x => x.NameAr).Name();
        RuleFor(x => x.NameEn).Name();
        RuleFor(x => x.UnitId).GreaterThan(0);
        RuleFor(x => x.CostPrice).GreaterThanOrEqualTo(0);
        RuleFor(x => x.SalePrice).GreaterThanOrEqualTo(0);
        RuleFor(x => x.DistributorPrice).GreaterThanOrEqualTo(0).When(x => x.DistributorPrice.HasValue);
        RuleFor(x => x.WeightKg).GreaterThanOrEqualTo(0);
        RuleFor(x => x.ReorderLevel).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Barcode).MaximumLength(50);
        // pack: a unit and a size together, the size counts base units (e.g. 24 pieces per carton)
        RuleFor(x => x.PackSize).NotNull().WithMessage("Enter the number of base units in one pack.").When(x => x.PackUnitId is not null);
        RuleFor(x => x.PackUnitId).NotNull().WithMessage("Choose the pack unit.").When(x => x.PackSize is not null);
        RuleFor(x => x.PackSize).GreaterThan(0).When(x => x.PackSize is not null);
        RuleFor(x => x.PackUnitId).NotEqual(x => (int?)x.UnitId).WithMessage("The pack unit must differ from the base unit.").When(x => x.PackUnitId is not null);
    }
}

public class WarehouseValidator : AbstractValidator<Warehouse>
{
    public WarehouseValidator() { RuleFor(x => x.Code).Code(); RuleFor(x => x.NameAr).Name(); RuleFor(x => x.NameEn).Name(); RuleFor(x => x.Address).MaximumLength(300); }
}

public class SupplierValidator : AbstractValidator<Supplier>
{
    public SupplierValidator()
    {
        RuleFor(x => x.Code).Code();
        RuleFor(x => x.NameAr).Name();
        RuleFor(x => x.NameEn).Name();
        RuleFor(x => x.Email).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).MaximumLength(30);
    }
}

public class CustomerValidator : AbstractValidator<Customer>
{
    public CustomerValidator()
    {
        RuleFor(x => x.Code).Code();
        RuleFor(x => x.NameAr).Name();
        RuleFor(x => x.NameEn).Name();
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Email).EmailAddress().When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).MaximumLength(30);
        RuleFor(x => x.CreditLimit).GreaterThanOrEqualTo(0);
    }
}

public class DeliveryZoneValidator : AbstractValidator<DeliveryZone>
{
    public DeliveryZoneValidator()
    {
        RuleFor(x => x.Code).Code();
        RuleFor(x => x.NameAr).Name();
        RuleFor(x => x.NameEn).Name();
        RuleFor(x => x.DeliveryDays).Must(d => d >= 0 && (int)d <= 127).WithMessage("Unknown delivery day.");
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public class CustomerAddressValidator : AbstractValidator<CustomerAddress>
{
    public CustomerAddressValidator()
    {
        RuleFor(x => x.CustomerId).GreaterThan(0);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Address).NotEmpty().MaximumLength(300);
        RuleFor(x => x.ContactName).MaximumLength(100);
        RuleFor(x => x.Phone).MaximumLength(30);
        RuleFor(x => x.Phone2).MaximumLength(30);
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public class DriverValidator : AbstractValidator<Driver>
{
    public DriverValidator() { RuleFor(x => x.Name).Name(); RuleFor(x => x.Phone).MaximumLength(30); }
}

public class VehicleValidator : AbstractValidator<Vehicle>
{
    public VehicleValidator() { RuleFor(x => x.PlateNumber).NotEmpty().MaximumLength(20); RuleFor(x => x.CapacityKg).GreaterThanOrEqualTo(0); }
}
