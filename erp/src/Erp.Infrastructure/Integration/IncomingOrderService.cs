using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Erp.Application.Common;
using Erp.Application.Integration;
using Erp.Domain.Entities;
using Erp.Infrastructure.Common;
using Erp.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Erp.Infrastructure.Integration;

/// <summary>
/// Receives orders from the website and stores each one exactly once. Storing an order is all it does:
/// no customer or item is created or matched, no stock is reserved or moved, and nothing is posted to the books.
/// </summary>
public class IncomingOrderService(AppDbContext db, DocumentNumbering numbers) : IIncomingOrderService
{
    /// <summary>
    /// Orders arriving together compete for the next number; the losers wait a short random moment and try again.
    /// If every attempt loses, the error stays a 5xx: the sender retries later. It must never look like a 409 (a different order).
    /// </summary>
    private const int MaxAttempts = 10;

    public async Task<(IncomingOrderReceipt Receipt, bool Replayed)> ReceiveAsync(string source, IncomingOrderInput input, CancellationToken ct)
    {
        var hash = Fingerprint(input);
        for (var attempt = 1; ; attempt++)
        {
            var existing = await FindAsync(input.ExternalId, ct);
            if (existing is not null) return (ReplayOrConflict(existing, hash), true);

            var order = Build(source, input, hash);
            order.Number = await numbers.NextAsync(SequenceKeys.IncomingOrder, ct);
            db.IncomingOrders.Add(order);
            try
            {
                await db.SaveChangesAsync(ct);
                return (Receipt(order), false);
            }
            catch (DbUpdateException ex) when (attempt < MaxAttempts && (ex is DbUpdateConcurrencyException || IsUniqueViolation(ex)))
            {
                // Either the same order was stored by a parallel resend (the next lookup finds it),
                // or another order took the next number at the same moment (try again with a fresh number).
                db.ChangeTracker.Clear();
                await Task.Delay(Random.Shared.Next(5, 25) * attempt, ct);
            }
        }
    }

    public async Task<IReadOnlyList<IncomingOrderRow>> ListAsync(CancellationToken ct) =>
        await db.IncomingOrders.AsNoTracking()
            .OrderByDescending(o => o.Id)
            .Take(500)
            .Select(o => new IncomingOrderRow(o.Id, o.Number, o.Source, o.ExternalReference, o.Status, o.SubmittedAt, o.CreatedAt,
                o.CustomerName, o.BusinessName, o.Phone, o.City, o.Lines.Count))
            .ToListAsync(ct);

    public async Task<IncomingOrderView> GetAsync(int id, CancellationToken ct)
    {
        var o = await db.IncomingOrders.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("Not found.");
        return new IncomingOrderView(o.Id, o.Number, o.Source, o.ExternalId, o.ExternalReference, o.Status, o.SubmittedAt, o.CreatedAt,
            o.CustomerName, o.Phone, o.BusinessName, o.City, o.Area, o.Address, o.Email, o.WhatsApp, o.CustomerNote,
            o.Lines.OrderBy(l => l.Id).Select(l => new IncomingOrderLineView(l.ExternalProductId, l.ProductSlug, l.ProductName, l.ProductNameEn,
                l.CartonQuantity, l.UnitQuantity, l.UnitsPerCarton, l.TotalUnits)).ToList());
    }

    private Task<IncomingOrder?> FindAsync(Guid externalId, CancellationToken ct) =>
        db.IncomingOrders.AsNoTracking().FirstOrDefaultAsync(o => o.ExternalId == externalId, ct);

    private static IncomingOrderReceipt ReplayOrConflict(IncomingOrder existing, string hash) =>
        existing.PayloadHash == hash ? Receipt(existing) : throw new IncomingOrderConflictException(existing.Number);

    private static IncomingOrderReceipt Receipt(IncomingOrder o) => new(o.Id, o.Number, o.ExternalId, o.Status, o.CreatedAt);

    private static IncomingOrder Build(string source, IncomingOrderInput input, string hash) => new()
    {
        Source = source,
        ExternalId = input.ExternalId,
        ExternalReference = input.ExternalReference!.Trim(),
        PayloadHash = hash,
        SubmittedAt = input.SubmittedAt!.Value.ToUniversalTime(),
        Status = IncomingOrderStatus.Received,
        CustomerName = input.CustomerName!,
        Phone = input.Phone!,
        BusinessName = input.BusinessName!,
        City = input.City!,
        Area = Blank(input.Area),
        Address = Blank(input.Address),
        Email = Blank(input.Email),
        WhatsApp = Blank(input.WhatsApp),
        CustomerNote = Blank(input.CustomerNote),
        Lines = input.Lines!.Select(l => new IncomingOrderLine
        {
            ExternalProductId = l.ProductId,
            ProductSlug = l.ProductSlug!,
            ProductName = l.ProductName!,
            ProductNameEn = Blank(l.ProductNameEn),
            CartonQuantity = l.CartonQuantity,
            UnitQuantity = l.UnitQuantity,
            UnitsPerCarton = l.UnitsPerCarton,
            TotalUnits = l.TotalUnits,
        }).ToList(),
    };

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>SHA-256 of the order's content in a fixed form (lines in product order, empty text treated as missing).</summary>
    public static string Fingerprint(IncomingOrderInput input)
    {
        var canonical = new object?[]
        {
            input.ExternalId.ToString("D"), input.ExternalReference?.Trim(), input.SubmittedAt?.ToUniversalTime().ToString("O"),
            input.CustomerName, input.Phone, input.BusinessName, input.City,
            Blank(input.Area), Blank(input.Address), Blank(input.Email), Blank(input.WhatsApp), Blank(input.CustomerNote),
            (input.Lines ?? [])
                .OrderBy(l => l.ProductId ?? 0).ThenBy(l => l.ProductSlug, StringComparer.Ordinal)
                .Select(l => new object?[] { l.ProductId, l.ProductSlug, l.ProductName, Blank(l.ProductNameEn), l.CartonQuantity, l.UnitQuantity, l.UnitsPerCarton, l.TotalUnits })
                .ToArray(),
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is SqlException { Number: 2601 or 2627 };
}
