using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Tests;

/// <summary>
/// A test that only means something on a real database: EF InMemory enforces neither unique indexes nor row versions,
/// so races cannot be checked there. Skipped (and reported as skipped) unless ERP_TEST_SQLSERVER is set.
/// </summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (!ErpFactory.UsesSqlServer) Skip = $"needs a real SQL Server: set {ErpFactory.SqlServerVariable}";
    }
}

/// <summary>
/// W2: orders from the website arrive through a limited Integration account and are stored exactly once.
/// Storing them changes nothing else in the ERP: no sales order, no stock, no journal entry.
/// </summary>
public class IncomingOrderTests(ErpFactory factory) : IClassFixture<ErpFactory>
{
    private const string Url = "/api/v1/integration/incoming-orders";
    private const string Password = "Passw0rd!x";

    private sealed record Session(HttpClient Client, string Csrf);

    private async Task<Session> LoginAsync(string email, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return new Session(client, json.GetProperty("data").GetProperty("csrfToken").GetString()!);
    }

    private Task<Session> AdminAsync() => LoginAsync("admin@shannana.local", "Admin#12345");

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string url, object? body = null, string? csrf = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (csrf is not null && method != HttpMethod.Get) req.Headers.Add("X-CSRF-Token", csrf);
        var res = await client.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, string.IsNullOrEmpty(text) || !text.TrimStart().StartsWith('{') ? default : JsonDocument.Parse(text).RootElement);
    }

    private static string Uid() => Guid.NewGuid().ToString("N")[..8];

    private async Task<string> NewUserAsync(Session admin, params string[] roles)
    {
        var email = $"int-{Uid()}@test.local";
        var (status, body) = await SendAsync(admin.Client, HttpMethod.Post, "/api/v1/users", new { email, fullName = "Website", password = Password, roles }, admin.Csrf);
        Assert.True(status == HttpStatusCode.Created, $"create user -> {(int)status}: {body}");
        return email;
    }

    /// <summary>What the website's worker does: bearer token, no cookies, no CSRF.</summary>
    private async Task<HttpClient> BearerAsync(string email)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var res = await client.PostAsJsonAsync("/api/v1/auth/token", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var token = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<HttpClient> WebsiteAsync() => await BearerAsync(await NewUserAsync(await AdminAsync(), "Integration"));

    private static Dictionary<string, object?> Order(Guid? id = null, string note = "اتصلوا قبل التوصيل") => new()
    {
        ["externalId"] = id ?? Guid.NewGuid(),
        ["externalReference"] = "SF-000123",
        ["submittedAt"] = "2026-12-26T09:30:00.000Z",
        ["customerName"] = "عميل تجريبي",
        ["phone"] = "+963933000000",
        ["businessName"] = "محل تجريبي",
        ["city"] = "دمشق",
        ["area"] = "المزة",
        ["address"] = null,
        ["email"] = null,
        ["whatsApp"] = null,
        ["customerNote"] = note,
        ["lines"] = new object[]
        {
            new { productId = 7, productSlug = "ketchup", productName = "كاتشب", productNameEn = "Ketchup", cartonQuantity = 2, unitQuantity = 3, unitsPerCarton = 12, totalUnits = 27 },
            new { productId = 9, productSlug = "hot-sauce", productName = "صوص حار", productNameEn = (string?)null, cartonQuantity = 0, unitQuantity = 5, unitsPerCarton = (int?)null, totalUnits = 5 },
        },
    };

    private async Task<(int Sales, int Movements, int Journals, int Customers, int Items)> ErpTotalsAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.SalesOrders.CountAsync(), await db.StockMovements.CountAsync(), await db.JournalEntries.CountAsync(),
            await db.Customers.CountAsync(), await db.Items.CountAsync());
    }

    private async Task<int> StoredCountAsync(Guid externalId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().IncomingOrders.CountAsync(o => o.ExternalId == externalId);
    }

    [Fact]
    public async Task A_website_order_is_stored_once_and_a_resend_gets_the_same_answer()
    {
        var site = await WebsiteAsync();
        var before = await ErpTotalsAsync();
        var order = Order();

        var (s1, first) = await SendAsync(site, HttpMethod.Post, Url, order);
        Assert.True(s1 == HttpStatusCode.Created, $"{(int)s1}: {first}");
        var receipt = first.GetProperty("data");
        Assert.Matches(@"^WEB-\d{6}$", receipt.GetProperty("number").GetString());
        Assert.Equal("Received", receipt.GetProperty("status").GetString());

        // the response was lost on the way back: the website sends the same order again
        var (s2, second) = await SendAsync(site, HttpMethod.Post, Url, order);
        Assert.Equal(HttpStatusCode.OK, s2);
        Assert.Equal(receipt.GetProperty("id").GetInt32(), second.GetProperty("data").GetProperty("id").GetInt32());
        Assert.Equal(receipt.GetProperty("number").GetString(), second.GetProperty("data").GetProperty("number").GetString());

        Assert.Equal(1, await StoredCountAsync((Guid)order["externalId"]!));
        Assert.Equal(before, await ErpTotalsAsync()); // no sales order, no stock movement, no journal, no customer or item created
    }

    [Fact]
    public async Task The_same_external_id_with_different_content_is_refused()
    {
        var site = await WebsiteAsync();
        var id = Guid.NewGuid();
        var (s1, first) = await SendAsync(site, HttpMethod.Post, Url, Order(id));
        Assert.Equal(HttpStatusCode.Created, s1);
        var number = first.GetProperty("data").GetProperty("number").GetString()!;

        var (s2, conflict) = await SendAsync(site, HttpMethod.Post, Url, Order(id, note: "شي تاني"));
        Assert.Equal(HttpStatusCode.Conflict, s2);
        Assert.Contains(number, conflict.GetProperty("message").GetString());
        Assert.Equal(1, await StoredCountAsync(id));
    }

    [SqlServerFact]
    public async Task Parallel_resends_store_one_order()
    {
        var site = await WebsiteAsync();
        var order = Order();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SendAsync(site, HttpMethod.Post, Url, order)));
        Assert.All(results, r => Assert.True(r.Status is HttpStatusCode.Created or HttpStatusCode.OK, $"{(int)r.Status}: {r.Body}"));
        Assert.Single(results.Select(r => r.Body.GetProperty("data").GetProperty("id").GetInt32()).Distinct());
        Assert.Equal(1, await StoredCountAsync((Guid)order["externalId"]!));
    }

    [SqlServerFact]
    public async Task Different_orders_sent_at_the_same_time_get_distinct_numbers()
    {
        var site = await WebsiteAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SendAsync(site, HttpMethod.Post, Url, Order())));
        Assert.All(results, r => Assert.True(r.Status == HttpStatusCode.Created, $"{(int)r.Status}: {r.Body}"));
        var numbers = results.Select(r => r.Body.GetProperty("data").GetProperty("number").GetString()).ToList();
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
    }

    [Fact]
    public async Task Invalid_orders_are_refused_and_nothing_is_stored()
    {
        var site = await WebsiteAsync();

        var wrongTotal = Order();
        wrongTotal["lines"] = new object[] { new { productId = 7, productSlug = "ketchup", productName = "كاتشب", cartonQuantity = 2, unitQuantity = 3, unitsPerCarton = 12, totalUnits = 99 } };
        var noLines = Order();
        noLines["lines"] = Array.Empty<object>();
        var noPhone = Order();
        noPhone["phone"] = "";
        var cartonsWithoutPacking = Order();
        cartonsWithoutPacking["lines"] = new object[] { new { productId = 7, productSlug = "ketchup", productName = "كاتشب", cartonQuantity = 2, unitQuantity = 0, unitsPerCarton = (int?)null, totalUnits = 2 } };
        var sameProductTwice = Order();
        sameProductTwice["lines"] = new object[]
        {
            new { productId = 7, productSlug = "ketchup", productName = "كاتشب", cartonQuantity = 0, unitQuantity = 1, totalUnits = 1 },
            new { productId = 7, productSlug = "ketchup", productName = "كاتشب", cartonQuantity = 0, unitQuantity = 2, totalUnits = 2 },
        };

        foreach (var bad in new[] { wrongTotal, noLines, noPhone, cartonsWithoutPacking, sameProductTwice })
        {
            var (status, body) = await SendAsync(site, HttpMethod.Post, Url, bad);
            Assert.True(status == HttpStatusCode.BadRequest, $"{(int)status}: {body}");
            Assert.Equal(0, await StoredCountAsync((Guid)bad["externalId"]!));
        }
    }

    [Fact]
    public async Task The_integration_account_can_do_nothing_else()
    {
        var site = await WebsiteAsync();
        foreach (var url in new[] { "/api/v1/items", "/api/v1/customers", "/api/v1/incoming-orders", "/api/v1/users", "/api/v1/driver/trips" })
        {
            var (status, _) = await SendAsync(site, HttpMethod.Get, url);
            Assert.True(status == HttpStatusCode.Forbidden, $"GET {url} -> {(int)status}");
        }
        var (post, _) = await SendAsync(site, HttpMethod.Post, "/api/v1/customers", new { code = "C" + Uid(), nameAr = "x", nameEn = "x", type = "Retail" });
        Assert.Equal(HttpStatusCode.Forbidden, post);
    }

    [Fact]
    public async Task Only_the_integration_account_may_send_orders_and_staff_can_read_them()
    {
        var admin = await AdminAsync();
        var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(anonymous, HttpMethod.Post, Url, Order())).Status);

        // a normal staff account, even the Admin, cannot pose as the website
        var sales = await BearerAsync(await NewUserAsync(admin, "Sales"));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(sales, HttpMethod.Post, Url, Order())).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(admin.Client, HttpMethod.Post, Url, Order(), admin.Csrf)).Status);

        var site = await WebsiteAsync();
        var order = Order();
        var (created, receipt) = await SendAsync(site, HttpMethod.Post, Url, order);
        Assert.Equal(HttpStatusCode.Created, created);
        var id = receipt.GetProperty("data").GetProperty("id").GetInt32();

        var (listed, list) = await SendAsync(sales, HttpMethod.Get, "/api/v1/incoming-orders");
        Assert.Equal(HttpStatusCode.OK, listed);
        Assert.Contains(list.GetProperty("data").EnumerateArray(), r => r.GetProperty("id").GetInt32() == id);

        var (got, view) = await SendAsync(sales, HttpMethod.Get, $"/api/v1/incoming-orders/{id}");
        Assert.Equal(HttpStatusCode.OK, got);
        var data = view.GetProperty("data");
        Assert.Equal((Guid)order["externalId"]!, data.GetProperty("externalId").GetGuid());
        Assert.Equal("SF-000123", data.GetProperty("externalReference").GetString());
        Assert.Equal(2, data.GetProperty("lines").GetArrayLength());
        Assert.Equal(27, data.GetProperty("lines")[0].GetProperty("totalUnits").GetInt32());
    }

    [Fact]
    public async Task The_integration_role_cannot_be_combined_with_another_role()
    {
        var admin = await AdminAsync();
        var (status, body) = await SendAsync(admin.Client, HttpMethod.Post, "/api/v1/users",
            new { email = $"mix-{Uid()}@test.local", fullName = "Mixed", password = Password, roles = new[] { "Integration", "Sales" } }, admin.Csrf);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("The Integration role cannot be combined with other roles.", body.GetProperty("message").GetString());
    }
}
