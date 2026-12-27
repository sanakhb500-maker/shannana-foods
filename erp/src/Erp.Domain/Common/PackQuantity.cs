namespace Erp.Domain.Common;

/// <summary>Splits a base-unit quantity into whole packs and the loose rest, e.g. 245 pieces at 24 per carton = 10 cartons + 5 pieces.</summary>
public static class PackQuantity
{
    /// <returns>Whole packs and the remaining base units (same sign as the quantity); (0, quantity) when the item has no pack.</returns>
    public static (decimal Packs, decimal Loose) Split(decimal quantity, decimal? packSize)
    {
        if (packSize is not > 0) return (0m, quantity);
        var packs = decimal.Truncate(quantity / packSize.Value);
        return (packs, quantity - packs * packSize.Value);
    }
}
