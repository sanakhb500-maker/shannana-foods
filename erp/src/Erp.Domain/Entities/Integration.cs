namespace Erp.Domain.Entities;

/// <summary>
/// Where an incoming order stands in the ERP. For now an order is only received and stored: reviewing it, matching the
/// customer and items, and turning it into a sales order come later, once the owner has settled those rules.
/// </summary>
public enum IncomingOrderStatus
{
    Received = 0,
}

/// <summary>
/// An order that arrived from outside the ERP (today: the website's guest checkout), kept exactly as it was sent.
/// It is a request, not a sales document: it holds no prices, touches no stock and posts nothing to the books.
/// The sender's id (<see cref="ExternalId"/>) is unique, so a resent order is recognised and stored only once.
/// </summary>
public class IncomingOrder : Erp.Domain.Common.AuditableEntity
{
    /// <summary>The sending system, e.g. "website".</summary>
    public string Source { get; set; } = "";
    /// <summary>The sender's stable id for the order (the website's public id).</summary>
    public Guid ExternalId { get; set; }
    /// <summary>The number the customer was shown, e.g. "SF-000123".</summary>
    public string ExternalReference { get; set; } = "";
    /// <summary>The ERP's own number, e.g. "WEB-000001", given when the order is stored.</summary>
    public string Number { get; set; } = "";
    /// <summary>SHA-256 of the order's content as received: a resend with other content under the same id is refused.</summary>
    public string PayloadHash { get; set; } = "";
    /// <summary>When the customer submitted the order on the sending system (UTC).</summary>
    public DateTime SubmittedAt { get; set; }
    public IncomingOrderStatus Status { get; set; } = IncomingOrderStatus.Received;

    // the customer's details, as typed on the website (not yet matched to a Customer record)
    public string CustomerName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string BusinessName { get; set; } = "";
    public string City { get; set; } = "";
    public string? Area { get; set; }
    public string? Address { get; set; }
    public string? Email { get; set; }
    public string? WhatsApp { get; set; }
    public string? CustomerNote { get; set; }

    public List<IncomingOrderLine> Lines { get; set; } = [];
}

/// <summary>One product of an incoming order, in the sender's terms (its product id, name and packing).</summary>
public class IncomingOrderLine
{
    public int Id { get; set; }
    public int IncomingOrderId { get; set; }
    /// <summary>The product's id on the sending system. Matching it to an ERP item is part of the later review step.</summary>
    public int? ExternalProductId { get; set; }
    public string ProductSlug { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string? ProductNameEn { get; set; }
    public int CartonQuantity { get; set; }
    public int UnitQuantity { get; set; }
    /// <summary>Pieces per carton at the time of the order; null for a product not sold by the carton.</summary>
    public int? UnitsPerCarton { get; set; }
    public int TotalUnits { get; set; }
}
