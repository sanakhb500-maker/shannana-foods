using Erp.Domain.Entities;

namespace Erp.Application.Integration;

/// <summary>
/// An order sent by another system (the website). <see cref="ExternalId"/> is the sender's stable id for the order:
/// sending the same order again is safe and returns the stored one.
/// </summary>
public sealed record IncomingOrderInput(
    Guid ExternalId,
    string? ExternalReference,
    DateTime? SubmittedAt,
    string? CustomerName,
    string? Phone,
    string? BusinessName,
    string? City,
    string? Area,
    string? Address,
    string? Email,
    string? WhatsApp,
    string? CustomerNote,
    List<IncomingOrderLineInput>? Lines);

public sealed record IncomingOrderLineInput(
    int? ProductId,
    string? ProductSlug,
    string? ProductName,
    string? ProductNameEn,
    int CartonQuantity,
    int UnitQuantity,
    int? UnitsPerCarton,
    int TotalUnits);

/// <summary>What the sender gets back, the first time and on every resend.</summary>
public sealed record IncomingOrderReceipt(int Id, string Number, Guid ExternalId, IncomingOrderStatus Status, DateTime ReceivedAt);

public sealed record IncomingOrderRow(int Id, string Number, string Source, string ExternalReference, IncomingOrderStatus Status,
    DateTime SubmittedAt, DateTime ReceivedAt, string CustomerName, string BusinessName, string Phone, string City, int LineCount);

public sealed record IncomingOrderLineView(int? ExternalProductId, string ProductSlug, string ProductName, string? ProductNameEn,
    int CartonQuantity, int UnitQuantity, int? UnitsPerCarton, int TotalUnits);

public sealed record IncomingOrderView(int Id, string Number, string Source, Guid ExternalId, string ExternalReference, IncomingOrderStatus Status,
    DateTime SubmittedAt, DateTime ReceivedAt, string CustomerName, string Phone, string BusinessName, string City,
    string? Area, string? Address, string? Email, string? WhatsApp, string? CustomerNote, IReadOnlyList<IncomingOrderLineView> Lines);

public interface IIncomingOrderService
{
    /// <summary>
    /// Stores an incoming order once. Returns the stored order and whether it already existed (a resend).
    /// A resend of the same id with different content is refused with <see cref="IncomingOrderConflictException"/>.
    /// </summary>
    Task<(IncomingOrderReceipt Receipt, bool Replayed)> ReceiveAsync(string source, IncomingOrderInput input, CancellationToken ct);

    Task<IReadOnlyList<IncomingOrderRow>> ListAsync(CancellationToken ct);

    Task<IncomingOrderView> GetAsync(int id, CancellationToken ct);
}

/// <summary>The external id was already used for an order with different content (maps to HTTP 409).</summary>
public sealed class IncomingOrderConflictException(string number) : Exception($"Order {number} was already received with different content.")
{
    public string Number { get; } = number;
}
