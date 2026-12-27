using Erp.Domain.Common;

namespace Erp.Domain.Entities;

// NOTE: entities carry scalar properties and foreign-key ids only (no navigation
// properties) so they can be used directly as API contracts.

public class Currency : AuditableEntity
{
    public string Code { get; set; } = "";      // ISO 4217, e.g. USD
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string Symbol { get; set; } = "";
    /// <summary>Exactly one currency is the local/base currency.</summary>
    public bool IsLocal { get; set; }
}

/// <summary>1 unit of <see cref="CurrencyId"/> = <see cref="Rate"/> units of the local currency.</summary>
public class ExchangeRate : AuditableEntity
{
    public int CurrencyId { get; set; }
    public DateOnly Date { get; set; }
    public decimal Rate { get; set; }
}

public class Unit : AuditableEntity
{
    public string Code { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
}

public class ItemCategory : AuditableEntity
{
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
}

public class Item : AuditableEntity
{
    public string Code { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public int UnitId { get; set; }
    public int? CategoryId { get; set; }
    public string? Barcode { get; set; }
    /// <summary>Standard/initial cost in local currency (moving-average cost is computed in the inventory phase).</summary>
    public decimal CostPrice { get; set; }
    /// <summary>Retail price list (local currency).</summary>
    public decimal SalePrice { get; set; }
    /// <summary>Distributor price list (local currency). Empty = distributors pay the retail price.</summary>
    public decimal? DistributorPrice { get; set; }
    /// <summary>Weight of one unit in kg, used to check a trip against the vehicle's capacity (0 = unknown).</summary>
    public decimal WeightKg { get; set; }
    public decimal ReorderLevel { get; set; }

    // Packaging. Quantities, prices, costs and stock are always kept in the base unit (UnitId), e.g. a piece or a kg.
    // The pack only describes how many base units one pack holds, so "245" can be shown as "10 cartons + 5 pieces".
    // Both are empty for an item sold only by its base unit. The factory confirmed a fixed number of pieces per carton.
    /// <summary>The pack unit, e.g. carton or 25 kg bag (must differ from the base unit).</summary>
    public int? PackUnitId { get; set; }
    /// <summary>Base units in one pack, e.g. 24 pieces per carton. Fixed once the item has stock movements.</summary>
    public decimal? PackSize { get; set; }
}

public class Warehouse : AuditableEntity
{
    public string Code { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string? Address { get; set; }
}

public class Supplier : AuditableEntity
{
    public string Code { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? TaxNumber { get; set; }
    public int? CurrencyId { get; set; }
}

public enum CustomerType { Retail = 1, Distributor = 2 }

public class Customer : AuditableEntity
{
    // Type is the price tier: Retail uses the retail price list, Distributor the wholesale (distributor) price list.
    public string Code { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    public CustomerType Type { get; set; } = CustomerType.Retail;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? TaxNumber { get; set; }
    public int? CurrencyId { get; set; }
    public decimal CreditLimit { get; set; }
    /// <summary>Delivery zone of the main address (<see cref="Address"/>). Branches carry their own.</summary>
    public int? DeliveryZoneId { get; set; }
}

/// <summary>
/// A branch / delivery address of a customer, with its own phones and zone. A customer without branches is
/// delivered to its main address. Sales orders and delivery notes may name one as their ship-to address.
/// </summary>
public class CustomerAddress : AuditableEntity
{
    public int CustomerId { get; set; }
    /// <summary>Branch name, unique per customer, e.g. "Main shop" or "Mezzeh branch".</summary>
    public string Name { get; set; } = "";
    public string? ContactName { get; set; }
    public string? Phone { get; set; }
    public string? Phone2 { get; set; }
    public string? City { get; set; }
    public string Address { get; set; } = "";
    public int? DeliveryZoneId { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Days a delivery zone is served (a zone may be served on several days).</summary>
[Flags]
public enum WeekDays
{
    None = 0,
    Saturday = 1,
    Sunday = 2,
    Monday = 4,
    Tuesday = 8,
    Wednesday = 16,
    Thursday = 32,
    Friday = 64,
}

/// <summary>A fixed distribution area / line. The factory's own list of zones and days is entered by the user (nothing is seeded).</summary>
public class DeliveryZone : AuditableEntity
{
    public string Code { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string NameEn { get; set; } = "";
    /// <summary>Days the zone is usually served; None = not set yet.</summary>
    public WeekDays DeliveryDays { get; set; }
    public string? Notes { get; set; }
}

public class Driver : AuditableEntity
{
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? LicenseNumber { get; set; }
    /// <summary>The login (user account with the Driver role) this driver signs in with on the mobile app.</summary>
    public int? UserId { get; set; }
}

public class Vehicle : AuditableEntity
{
    public string PlateNumber { get; set; } = "";
    public string? Description { get; set; }
    public decimal CapacityKg { get; set; }
}
