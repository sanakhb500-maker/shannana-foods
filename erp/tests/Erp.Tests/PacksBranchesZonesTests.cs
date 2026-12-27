using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Domain.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Tests;

/// <summary>
/// A1: item packs (base unit + pack unit + pack size), customer branches with their own phones and zone, delivery zones,
/// and the ship-to branch on sales orders and delivery notes, down to what the driver app receives.
/// </summary>
public class PacksBranchesZonesTests(ErpFactory factory) : IClassFixture<ErpFactory>
{
    private const int Local = 1;
    private const int Piece = 1;   // units seeded on a new database (generic, not factory data)
    private const int Carton = 2;
    private const int Kg = 3;

    private sealed record Session(HttpClient Client, string Csrf);

    private async Task<Session> AdminAsync()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "admin@shannana.local", password = "Admin#12345" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return new Session(client, json.GetProperty("data").GetProperty("csrfToken").GetString()!);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(Session s, HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (method != HttpMethod.Get) req.Headers.Add("X-CSRF-Token", s.Csrf);
        var res = await s.Client.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, string.IsNullOrEmpty(text) || !text.TrimStart().StartsWith('{') ? default : JsonDocument.Parse(text).RootElement);
    }

    private static async Task<JsonElement> OkAsync(Session s, HttpMethod m, string url, object? body = null, HttpStatusCode expect = HttpStatusCode.OK)
    {
        var (status, json) = await SendAsync(s, m, url, body);
        Assert.True(status == expect, $"{m} {url} -> {(int)status}: {json}");
        return json.GetProperty("data");
    }

    private static async Task<string> FailAsync(Session s, HttpMethod m, string url, object? body, HttpStatusCode expect = HttpStatusCode.BadRequest)
    {
        var (status, json) = await SendAsync(s, m, url, body);
        Assert.True(status == expect, $"{m} {url} -> {(int)status}: {json}");
        return json.ValueKind == JsonValueKind.Object && json.TryGetProperty("message", out var msg) ? msg.GetString() ?? "" : "";
    }

    private static string Uid() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
    private static int Id(JsonElement e) => e.GetProperty("id").GetInt32();

    private static object ItemBody(string code, int unitId = Piece, int? packUnitId = null, decimal? packSize = null, decimal salePrice = 0) =>
        new { code, nameAr = "صنف", nameEn = "Item", unitId, packUnitId, packSize, salePrice, reorderLevel = 1000 };

    private static async Task<int> WarehouseAsync(Session s) =>
        Id(await OkAsync(s, HttpMethod.Post, "/api/v1/warehouses", new { code = "W" + Uid(), nameAr = "مستودع", nameEn = "WH" }, HttpStatusCode.Created));

    private static async Task OpeningStockAsync(Session s, int wh, int item, decimal qty)
    {
        var adj = await OkAsync(s, HttpMethod.Post, "/api/v1/stockadjustments", new
        {
            date = "2026-11-01", warehouseId = wh, reason = "Opening", lines = new[] { new { itemId = item, countedQuantity = qty, unitCost = 2 } },
        }, HttpStatusCode.Created);
        await OkAsync(s, HttpMethod.Post, $"/api/v1/stockadjustments/{Id(adj)}/confirm");
    }

    private static async Task<int> CustomerAsync(Session s, string phone = "0911000000", string address = "Main street 1") =>
        Id(await OkAsync(s, HttpMethod.Post, "/api/v1/customers",
            new { code = "C" + Uid(), nameAr = "عميل", nameEn = "Customer", type = "Retail", phone, address }, HttpStatusCode.Created));

    private static async Task<int> ZoneAsync(Session s, object? days = null) =>
        Id(await OkAsync(s, HttpMethod.Post, "/api/v1/deliveryzones",
            new { code = "Z" + Uid(), nameAr = "منطقة", nameEn = "Zone", deliveryDays = days ?? "None" }, HttpStatusCode.Created));

    private static async Task<int> BranchAsync(Session s, int customer, string name, int? zone = null, string? phone = "0933111222") =>
        Id(await OkAsync(s, HttpMethod.Post, "/api/v1/customeraddresses", new
        {
            customerId = customer, name, contactName = "Abu Sami", phone, phone2 = "0944333444", city = "Damascus",
            address = $"{name} street 5", deliveryZoneId = zone,
        }, HttpStatusCode.Created));

    // =====================================================================
    //  Packs
    // =====================================================================

    [Fact]
    public void Pack_split_gives_whole_packs_and_the_loose_rest()
    {
        Assert.Equal((10m, 5m), PackQuantity.Split(245m, 24m));
        Assert.Equal((10m, 0m), PackQuantity.Split(240m, 24m));
        Assert.Equal((0m, 7m), PackQuantity.Split(7m, 24m));
        Assert.Equal((0m, 245m), PackQuantity.Split(245m, null));      // no pack: everything is loose base units
        Assert.Equal((2m, 5.5m), PackQuantity.Split(55.5m, 25m));      // a 25 kg bag of a raw material
        Assert.Equal((-1m, -2m), PackQuantity.Split(-26m, 24m));       // same sign as the quantity
    }

    [Fact]
    public async Task Stock_is_kept_in_base_units_and_reported_as_packs_plus_loose_units()
    {
        var s = await AdminAsync();
        var wh = await WarehouseAsync(s);
        var packed = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("P" + Uid(), Piece, Carton, 24), HttpStatusCode.Created));
        var loose = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("L" + Uid()), HttpStatusCode.Created));
        await OpeningStockAsync(s, wh, packed, 245);
        await OpeningStockAsync(s, wh, loose, 30);

        var item = await OkAsync(s, HttpMethod.Get, $"/api/v1/items/{packed}");
        Assert.Equal(Carton, item.GetProperty("packUnitId").GetInt32());
        Assert.Equal(24m, item.GetProperty("packSize").GetDecimal());

        var rows = (await OkAsync(s, HttpMethod.Get, $"/api/v1/stock/balances?warehouseId={wh}")).GetProperty("items");
        var p = rows.EnumerateArray().Single(r => r.GetProperty("itemId").GetInt32() == packed);
        Assert.Equal(245m, p.GetProperty("quantity").GetDecimal());       // stock itself stays in pieces
        Assert.Equal(10m, p.GetProperty("packs").GetDecimal());           // = 10 cartons
        Assert.Equal(5m, p.GetProperty("loose").GetDecimal());            //   + 5 pieces
        Assert.Equal(Piece, p.GetProperty("unitId").GetInt32());
        Assert.Equal(Carton, p.GetProperty("packUnitId").GetInt32());
        Assert.Equal(490m, p.GetProperty("value").GetDecimal());          // valuation unchanged: 245 x 2

        var l = rows.EnumerateArray().Single(r => r.GetProperty("itemId").GetInt32() == loose);
        Assert.Equal(0m, l.GetProperty("packs").GetDecimal());
        Assert.Equal(30m, l.GetProperty("loose").GetDecimal());
        Assert.Equal(JsonValueKind.Null, l.GetProperty("packSize").ValueKind);

        // the low-stock list carries the pack too, so it can be shown the same way
        var low = (await OkAsync(s, HttpMethod.Get, "/api/v1/stock/low-stock")).EnumerateArray().Single(r => r.GetProperty("itemId").GetInt32() == packed);
        Assert.Equal(24m, low.GetProperty("packSize").GetDecimal());
        Assert.Equal(Carton, low.GetProperty("packUnitId").GetInt32());
    }

    [Fact]
    public async Task An_incomplete_or_invalid_pack_is_refused()
    {
        var s = await AdminAsync();
        Assert.Equal("Validation failed.", await FailAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("B" + Uid(), Piece, Carton, null)));     // unit without size
        Assert.Equal("Validation failed.", await FailAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("B" + Uid(), Piece, null, 24)));         // size without unit
        Assert.Equal("Validation failed.", await FailAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("B" + Uid(), Piece, Carton, 0)));        // empty pack
        Assert.Equal("Validation failed.", await FailAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("B" + Uid(), Piece, Piece, 24)));       // pack = base unit

        var (status, json) = await SendAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("B" + Uid(), Piece, null, 24));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.True(json.GetProperty("errors").TryGetProperty("PackUnitId", out _), json.ToString());

        // a deactivated unit cannot become a pack unit
        var unit = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/units", new { code = "U" + Uid(), nameAr = "وحدة", nameEn = "Unit" }, HttpStatusCode.Created));
        await OkAsync(s, HttpMethod.Delete, $"/api/v1/units/{unit}");
        Assert.Equal("Pack unit not found or inactive.", await FailAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("B" + Uid(), Piece, unit, 12)));

        // a raw material bought in 25 kg bags and used by the kg
        var bag = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/units", new { code = "BAG" + Uid()[..4], nameAr = "كيس", nameEn = "Bag" }, HttpStatusCode.Created));
        var sugar = await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("S" + Uid(), Kg, bag, 25), HttpStatusCode.Created);
        Assert.Equal(25m, sugar.GetProperty("packSize").GetDecimal());
    }

    [Fact]
    public async Task Base_unit_and_pack_are_fixed_once_the_item_has_stock_movements()
    {
        var s = await AdminAsync();
        var wh = await WarehouseAsync(s);
        var code = "F" + Uid();
        var item = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody(code, Piece, Carton, 24), HttpStatusCode.Created));

        // no movements yet: a typo can still be fixed
        await OkAsync(s, HttpMethod.Put, $"/api/v1/items/{item}", ItemBody(code, Piece, Carton, 12));
        await OkAsync(s, HttpMethod.Put, $"/api/v1/items/{item}", ItemBody(code, Piece, Carton, 24));
        await OpeningStockAsync(s, wh, item, 48);

        const string fixedMsg = "The base unit and the pack of an item cannot change once it has stock movements.";
        Assert.Equal(fixedMsg, await FailAsync(s, HttpMethod.Put, $"/api/v1/items/{item}", ItemBody(code, Piece, Carton, 12)));
        Assert.Equal(fixedMsg, await FailAsync(s, HttpMethod.Put, $"/api/v1/items/{item}", ItemBody(code)));          // removing the pack
        Assert.Equal(fixedMsg, await FailAsync(s, HttpMethod.Put, $"/api/v1/items/{item}", ItemBody(code, Kg, Carton, 24))); // other base unit

        // everything else stays editable
        var edited = await OkAsync(s, HttpMethod.Put, $"/api/v1/items/{item}", ItemBody(code, Piece, Carton, 24, salePrice: 9));
        Assert.Equal(9m, edited.GetProperty("salePrice").GetDecimal());

        // an item that already moved without a pack may get one: it only adds the breakdown
        var plainCode = "G" + Uid();
        var plain = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody(plainCode), HttpStatusCode.Created));
        await OpeningStockAsync(s, wh, plain, 30);
        await OkAsync(s, HttpMethod.Put, $"/api/v1/items/{plain}", ItemBody(plainCode, Piece, Carton, 12));
        var row = (await OkAsync(s, HttpMethod.Get, $"/api/v1/stock/balances?warehouseId={wh}&itemId={plain}")).GetProperty("items")[0];
        Assert.Equal(2m, row.GetProperty("packs").GetDecimal());
        Assert.Equal(6m, row.GetProperty("loose").GetDecimal());
    }

    // =====================================================================
    //  Delivery zones
    // =====================================================================

    [Fact]
    public async Task Delivery_zones_store_several_days_and_reject_unknown_ones()
    {
        var s = await AdminAsync();
        var code = "Z" + Uid();
        var zone = await OkAsync(s, HttpMethod.Post, "/api/v1/deliveryzones",
            new { code, nameAr = "المزة", nameEn = "Mezzeh", deliveryDays = "Saturday, Tuesday", notes = "  " }, HttpStatusCode.Created);
        Assert.Equal("Saturday, Tuesday", zone.GetProperty("deliveryDays").GetString());
        Assert.Equal(JsonValueKind.Null, zone.GetProperty("notes").ValueKind);

        // days not set yet is valid: the factory's schedule is entered later
        await ZoneAsync(s);

        Assert.Equal("Validation failed.", await FailAsync(s, HttpMethod.Post, "/api/v1/deliveryzones",
            new { code = "Z" + Uid(), nameAr = "x", nameEn = "x", deliveryDays = 128 }));

        var listed = (await OkAsync(s, HttpMethod.Get, $"/api/v1/deliveryzones?q={code}")).GetProperty("items");
        Assert.Equal(1, listed.GetArrayLength());
    }

    [Fact]
    public async Task Only_fleet_managers_edit_zones_and_only_customer_managers_edit_branches()
    {
        var admin = await AdminAsync();
        var email = $"st-{Uid()}@test.local";
        await OkAsync(admin, HttpMethod.Post, "/api/v1/users", new { email, fullName = "Store", password = "Passw0rd!x", roles = new[] { "StoreKeeper" } }, HttpStatusCode.Created);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Passw0rd!x" });
        var csrf = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("csrfToken").GetString()!;
        var store = new Session(client, csrf);

        await FailAsync(store, HttpMethod.Post, "/api/v1/deliveryzones", new { code = "Z" + Uid(), nameAr = "x", nameEn = "x" }, HttpStatusCode.Forbidden);
        var customer = await CustomerAsync(admin);
        await FailAsync(store, HttpMethod.Post, "/api/v1/customeraddresses", new { customerId = customer, name = "B", address = "x" }, HttpStatusCode.Forbidden);
        // reading stays open to everyone signed in, like other master data
        await OkAsync(store, HttpMethod.Get, $"/api/v1/customeraddresses?customerId={customer}");
    }

    // =====================================================================
    //  Customer branches
    // =====================================================================

    [Fact]
    public async Task A_customer_has_several_branches_each_with_phones_and_a_zone()
    {
        var s = await AdminAsync();
        var zone = await ZoneAsync(s, "Monday, Thursday");
        var customer = await CustomerAsync(s);
        var other = await CustomerAsync(s);

        // the customer's main address can carry a zone too
        var c = await OkAsync(s, HttpMethod.Get, $"/api/v1/customers/{customer}");
        var main = new
        {
            code = c.GetProperty("code").GetString(), nameAr = "عميل", nameEn = "Customer", type = "Retail", phone = "0911000000",
            address = "Main street 1", deliveryZoneId = zone,
        };
        Assert.Equal(zone, (await OkAsync(s, HttpMethod.Put, $"/api/v1/customers/{customer}", main)).GetProperty("deliveryZoneId").GetInt32());

        var b1 = await BranchAsync(s, customer, "Mezzeh", zone);
        var b2 = await BranchAsync(s, customer, "Midan", null, phone: null);
        await BranchAsync(s, other, "Mezzeh");                    // the same branch name under another customer is fine

        var list = (await OkAsync(s, HttpMethod.Get, $"/api/v1/customeraddresses?customerId={customer}")).GetProperty("items");
        Assert.Equal([b1, b2], list.EnumerateArray().Select(Id).OrderBy(x => x));
        var first = list.EnumerateArray().Single(x => Id(x) == b1);
        Assert.Equal("0933111222", first.GetProperty("phone").GetString());
        Assert.Equal("0944333444", first.GetProperty("phone2").GetString());
        Assert.Equal(zone, first.GetProperty("deliveryZoneId").GetInt32());

        // found by any of its phones
        var byPhone = (await OkAsync(s, HttpMethod.Get, $"/api/v1/customeraddresses?customerId={customer}&q=0944333444")).GetProperty("items");
        Assert.Equal(2, byPhone.GetArrayLength());

        // a branch needs an address
        await FailAsync(s, HttpMethod.Post, "/api/v1/customeraddresses", new { customerId = customer, name = "No address", address = "" });
        // and stays with its customer
        Assert.Equal("A branch cannot be moved to another customer.",
            await FailAsync(s, HttpMethod.Put, $"/api/v1/customeraddresses/{b1}", new { customerId = other, name = "Mezzeh", address = "x" }));
    }

    /// <summary>Unique codes and branch names are database indexes, so they are checked on a real SQL Server.</summary>
    [SqlServerFact]
    public async Task Zone_codes_and_branch_names_per_customer_are_unique_in_the_database()
    {
        var s = await AdminAsync();
        var code = "Z" + Uid();
        await OkAsync(s, HttpMethod.Post, "/api/v1/deliveryzones", new { code, nameAr = "x", nameEn = "x" }, HttpStatusCode.Created);
        await FailAsync(s, HttpMethod.Post, "/api/v1/deliveryzones", new { code = code.ToLowerInvariant(), nameAr = "y", nameEn = "y" }, HttpStatusCode.Conflict);

        var customer = await CustomerAsync(s);
        var other = await CustomerAsync(s);
        await BranchAsync(s, customer, "Mezzeh");
        await BranchAsync(s, other, "Mezzeh");
        await FailAsync(s, HttpMethod.Post, "/api/v1/customeraddresses", new { customerId = customer, name = "Mezzeh", address = "x" }, HttpStatusCode.Conflict);
    }

    /// <summary>The database itself refuses a half pack or a pack equal to the base unit, whatever writes the row.</summary>
    [SqlServerFact]
    public async Task The_database_check_constraint_guards_the_pack()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Erp.Infrastructure.Persistence.AppDbContext>();
        foreach (var bad in new[] { "NULL, 24", $"{Carton}, NULL", $"{Carton}, 0", $"{Piece}, 24" })
        {
            var code = "K" + Uid();
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync(
                $"INSERT INTO Items (Code, NameAr, NameEn, UnitId, CostPrice, SalePrice, WeightKg, ReorderLevel, IsActive, CreatedAt, PackUnitId, PackSize) " +
                $"VALUES ('{code}', N'x', 'x', {Piece}, 0, 0, 0, 0, 1, SYSUTCDATETIME(), {bad})"));
            Assert.Contains("CK_Item_Pack", ex.Message);
        }
    }

    [Fact]
    public async Task Branches_and_customers_refuse_inactive_zones_and_customers()
    {
        var s = await AdminAsync();
        var zone = await ZoneAsync(s);
        await OkAsync(s, HttpMethod.Delete, $"/api/v1/deliveryzones/{zone}");
        var customer = await CustomerAsync(s);

        Assert.Equal("Delivery zone not found or inactive.", await FailAsync(s, HttpMethod.Post, "/api/v1/customeraddresses",
            new { customerId = customer, name = "B", address = "x", deliveryZoneId = zone }));
        Assert.Equal("Delivery zone not found or inactive.", await FailAsync(s, HttpMethod.Post, "/api/v1/customers",
            new { code = "C" + Uid(), nameAr = "x", nameEn = "x", type = "Retail", deliveryZoneId = zone }));

        await OkAsync(s, HttpMethod.Delete, $"/api/v1/customers/{customer}");
        Assert.Equal("Customer not found or inactive.", await FailAsync(s, HttpMethod.Post, "/api/v1/customeraddresses",
            new { customerId = customer, name = "B", address = "x" }));
    }

    // =====================================================================
    //  Ship-to branch on sales documents
    // =====================================================================

    private static object OrderBody(int customer, int item, int? shipTo) => new
    {
        date = "2026-11-05", customerId = customer, currencyId = Local, shipToAddressId = shipTo,
        lines = new[] { new { itemId = item, quantity = 30, unitPrice = 5, discountPercent = 0 } },
    };

    [Fact]
    public async Task A_sales_order_ships_to_one_of_its_own_customers_active_branches()
    {
        var s = await AdminAsync();
        var item = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("O" + Uid(), Piece, Carton, 24), HttpStatusCode.Created));
        var customer = await CustomerAsync(s);
        var other = await CustomerAsync(s);
        var branch = await BranchAsync(s, customer, "Mezzeh");
        var foreign = await BranchAsync(s, other, "Kafarsouseh");

        const string wrong = "The delivery address does not belong to this customer or is inactive.";
        Assert.Equal(wrong, await FailAsync(s, HttpMethod.Post, "/api/v1/salesorders", OrderBody(customer, item, foreign)));
        Assert.Equal(wrong, await FailAsync(s, HttpMethod.Post, "/api/v1/salesorders", OrderBody(customer, item, 999_999)));

        var so = await OkAsync(s, HttpMethod.Post, "/api/v1/salesorders", OrderBody(customer, item, branch), HttpStatusCode.Created);
        Assert.Equal(branch, so.GetProperty("shipToAddressId").GetInt32());

        // an order without a branch goes to the main address, exactly as before
        var plain = await OkAsync(s, HttpMethod.Post, "/api/v1/salesorders", OrderBody(customer, item, null), HttpStatusCode.Created);
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("shipToAddressId").ValueKind);

        // the branch closes before the order is confirmed: confirming is refused, picking another branch fixes it
        await OkAsync(s, HttpMethod.Delete, $"/api/v1/customeraddresses/{branch}");
        Assert.Equal(wrong, await FailAsync(s, HttpMethod.Post, $"/api/v1/salesorders/{Id(so)}/confirm", null));
        var other2 = await BranchAsync(s, customer, "Midan");
        await OkAsync(s, HttpMethod.Put, $"/api/v1/salesorders/{Id(so)}", OrderBody(customer, item, other2));
        var confirmed = await OkAsync(s, HttpMethod.Post, $"/api/v1/salesorders/{Id(so)}/confirm");
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());
        Assert.Equal(other2, confirmed.GetProperty("shipToAddressId").GetInt32());
    }

    [Fact]
    public async Task A_delivery_takes_the_orders_branch_unless_it_names_another()
    {
        var s = await AdminAsync();
        var wh = await WarehouseAsync(s);
        var item = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("D" + Uid(), Piece, Carton, 24), HttpStatusCode.Created));
        await OpeningStockAsync(s, wh, item, 500);
        var customer = await CustomerAsync(s);
        var mezzeh = await BranchAsync(s, customer, "Mezzeh");
        var midan = await BranchAsync(s, customer, "Midan");

        var so = await OkAsync(s, HttpMethod.Post, "/api/v1/salesorders", OrderBody(customer, item, mezzeh), HttpStatusCode.Created);
        so = await OkAsync(s, HttpMethod.Post, $"/api/v1/salesorders/{Id(so)}/confirm");
        var orderLine = so.GetProperty("lines")[0].GetProperty("id").GetInt32();

        object Delivery(int? shipTo, int qty) => new
        {
            date = "2026-11-06", customerId = customer, warehouseId = wh, salesOrderId = Id(so), currencyId = Local, shipToAddressId = shipTo,
            lines = new[] { new { salesOrderLineId = orderLine, itemId = item, quantity = qty, unitPrice = 5 } },
        };
        var inherited = await OkAsync(s, HttpMethod.Post, "/api/v1/deliverynotes", Delivery(null, 10), HttpStatusCode.Created);
        Assert.Equal(mezzeh, inherited.GetProperty("shipToAddressId").GetInt32());

        var overridden = await OkAsync(s, HttpMethod.Post, "/api/v1/deliverynotes", Delivery(midan, 10), HttpStatusCode.Created);
        Assert.Equal(midan, overridden.GetProperty("shipToAddressId").GetInt32());

        // confirming still moves stock in base units; the branch changes nothing there
        var confirmed = await OkAsync(s, HttpMethod.Post, $"/api/v1/deliverynotes/{Id(overridden)}/confirm");
        Assert.Equal("Confirmed", confirmed.GetProperty("status").GetString());
        var row = (await OkAsync(s, HttpMethod.Get, $"/api/v1/stock/balances?warehouseId={wh}&itemId={item}")).GetProperty("items")[0];
        Assert.Equal(490m, row.GetProperty("quantity").GetDecimal());
        Assert.Equal(20m, row.GetProperty("packs").GetDecimal());
        Assert.Equal(10m, row.GetProperty("loose").GetDecimal());

        var otherCustomer = await CustomerAsync(s);
        var foreign = await BranchAsync(s, otherCustomer, "Elsewhere");
        Assert.Equal("The delivery address does not belong to this customer or is inactive.",
            await FailAsync(s, HttpMethod.Put, $"/api/v1/deliverynotes/{Id(inherited)}", Delivery(foreign, 10)));
    }

    // =====================================================================
    //  What the driver app receives
    // =====================================================================

    /// <summary>The fields of a stop the installed driver app reads. They must stay exactly these.</summary>
    private static readonly string[] DriverStopFields =
    [
        "id", "sequence", "status", "notes", "actionAt", "deliveryNoteId", "deliveryNumber", "customerId", "customerNameAr", "customerNameEn",
        "phone", "address", "currencyId", "currencyCode", "totalAmount", "collected", "proofIds", "lines",
    ];

    [Fact]
    public async Task The_driver_app_gets_the_branch_address_and_phone_in_the_fields_it_already_reads()
    {
        var s = await AdminAsync();
        var wh = await WarehouseAsync(s);
        var item = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/items", ItemBody("R" + Uid(), Piece, Carton, 24), HttpStatusCode.Created));
        await OpeningStockAsync(s, wh, item, 500);
        var customer = await CustomerAsync(s, phone: "0911000000", address: "Main street 1");
        var branch = await BranchAsync(s, customer, "Mezzeh");
        var noPhoneBranch = await BranchAsync(s, customer, "Midan", phone: null);

        async Task<int> DeliveryAsync(int? shipTo)
        {
            var d = await OkAsync(s, HttpMethod.Post, "/api/v1/deliverynotes", new
            {
                date = "2026-11-06", customerId = customer, warehouseId = wh, currencyId = Local, shipToAddressId = shipTo,
                lines = new[] { new { itemId = item, quantity = 24, unitPrice = 5 } },
            }, HttpStatusCode.Created);
            await OkAsync(s, HttpMethod.Post, $"/api/v1/deliverynotes/{Id(d)}/confirm");
            return Id(d);
        }
        var toBranch = await DeliveryAsync(branch);
        var toMain = await DeliveryAsync(null);
        var toNoPhone = await DeliveryAsync(noPhoneBranch);

        // a driver with a phone login, and a trip with the three stops
        var driverId = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/drivers", new { name = "Driver " + Uid() }, HttpStatusCode.Created));
        var email = $"drv-{Uid()}@test.local";
        await OkAsync(s, HttpMethod.Post, "/api/v1/users", new { email, fullName = "Driver", password = "Passw0rd!x", roles = new[] { "Driver" }, driverId }, HttpStatusCode.Created);
        var vehicle = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/vehicles", new { plateNumber = "V-" + Uid(), capacityKg = 1000 }, HttpStatusCode.Created));
        var trip = Id(await OkAsync(s, HttpMethod.Post, "/api/v1/trips",
            new { date = "2026-11-07", driverId, vehicleId = vehicle, deliveryNoteIds = new[] { toBranch, toMain, toNoPhone } }, HttpStatusCode.Created));

        var phone = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var token = (await (await phone.PostAsJsonAsync("/api/v1/auth/token", new { email, password = "Passw0rd!x" })).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("token").GetString();
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await phone.GetAsync($"/api/v1/driver/trips/{trip}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var stops = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("stops").EnumerateArray().ToList();

        // the app's contract is unchanged: same fields, nothing added or removed
        foreach (var stop in stops)
            Assert.Equal(DriverStopFields.Order(), stop.EnumerateObject().Select(p => p.Name).Order());

        var b = stops.Single(x => x.GetProperty("deliveryNoteId").GetInt32() == toBranch);
        Assert.Equal("عميل — Mezzeh", b.GetProperty("customerNameAr").GetString());
        Assert.Equal("Customer — Mezzeh", b.GetProperty("customerNameEn").GetString());
        Assert.Equal("0933111222", b.GetProperty("phone").GetString());
        Assert.Equal("Damascus — Mezzeh street 5 — Abu Sami", b.GetProperty("address").GetString());

        var m = stops.Single(x => x.GetProperty("deliveryNoteId").GetInt32() == toMain);
        Assert.Equal("عميل", m.GetProperty("customerNameAr").GetString());
        Assert.Equal("0911000000", m.GetProperty("phone").GetString());
        Assert.Equal("Main street 1", m.GetProperty("address").GetString());

        // a branch with only a second phone gives that one
        var n = stops.Single(x => x.GetProperty("deliveryNoteId").GetInt32() == toNoPhone);
        Assert.Equal("0944333444", n.GetProperty("phone").GetString());

        // the office's trip screen sees which branch each stop goes to
        var detail = await OkAsync(s, HttpMethod.Get, $"/api/v1/trips/{trip}");
        var officeStops = detail.GetProperty("stops").EnumerateArray().ToList();
        Assert.Equal(branch, officeStops.Single(x => x.GetProperty("deliveryNoteId").GetInt32() == toBranch).GetProperty("shipToAddressId").GetInt32());
        Assert.Equal(JsonValueKind.Null, officeStops.Single(x => x.GetProperty("deliveryNoteId").GetInt32() == toMain).GetProperty("shipToAddressId").ValueKind);
    }
}
