using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Erp.Tests;

/// <summary>The admin's "reset password" on the Users screen: the new password works, the old one stops working.</summary>
public class PasswordResetTests(ErpFactory factory) : IClassFixture<ErpFactory>
{
    private const string OldPassword = "Passw0rd!x";
    private const string NewPassword = "N3wPassw0rd!y";

    private sealed record Session(HttpClient Client, string Csrf);

    private async Task<HttpStatusCode> LoginStatusAsync(string email, string password) =>
        (await factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password })).StatusCode;

    private async Task<HttpStatusCode> TokenStatusAsync(string email, string password) =>
        (await factory.CreateClient().PostAsJsonAsync("/api/v1/auth/token", new { email, password })).StatusCode;

    private async Task<Session> LoginAsync(string email, string password)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return new Session(client, (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("csrfToken").GetString()!);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(Session s, string url, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("X-CSRF-Token", s.Csrf);
        var res = await s.Client.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.TrimStart().StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }

    private async Task<(Session Admin, int Id, string Email)> NewUserAsync(string role = "Sales")
    {
        var admin = await LoginAsync("admin@shannana.local", "Admin#12345");
        var email = $"reset-{Guid.NewGuid():N}@test.local"[..40];
        var (status, body) = await PostAsync(admin, "/api/v1/users", new { email, fullName = "Reset", password = OldPassword, roles = new[] { role } });
        Assert.True(status == HttpStatusCode.Created, $"{(int)status}: {body}");
        return (admin, body.GetProperty("data").GetProperty("id").GetInt32(), email);
    }

    [Fact]
    public async Task Admin_resets_a_password_the_new_one_signs_in_and_the_old_one_is_refused()
    {
        var (admin, id, email) = await NewUserAsync();
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(email, OldPassword));

        var (status, body) = await PostAsync(admin, $"/api/v1/users/{id}/reset-password", new { newPassword = NewPassword });
        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {body}");

        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(email, NewPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(email, OldPassword));
    }

    [Fact]
    public async Task The_bearer_sign_in_of_an_integration_account_follows_the_reset_too()
    {
        var (admin, id, email) = await NewUserAsync("Integration");
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(email, OldPassword));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(admin, $"/api/v1/users/{id}/reset-password", new { newPassword = NewPassword })).Status);
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(email, NewPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(email, OldPassword));
    }

    [Fact]
    public async Task A_new_password_that_breaks_the_rules_is_refused_and_the_old_one_keeps_working()
    {
        var (admin, id, email) = await NewUserAsync();
        var (status, body) = await PostAsync(admin, $"/api/v1/users/{id}/reset-password", new { newPassword = "short" });
        Assert.True(status == HttpStatusCode.BadRequest, $"{(int)status}: {body}");
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(email, OldPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, await LoginStatusAsync(email, "short"));
    }

    [Fact]
    public async Task Only_an_admin_may_reset_passwords()
    {
        var (_, id, email) = await NewUserAsync();
        var (_, _, salesEmail) = await NewUserAsync();
        var sales = await LoginAsync(salesEmail, OldPassword);
        var (status, _) = await PostAsync(sales, $"/api/v1/users/{id}/reset-password", new { newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(email, OldPassword));
    }

    [Fact]
    public async Task Resetting_an_unknown_user_is_not_found()
    {
        var (admin, _, _) = await NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(admin, "/api/v1/users/999999/reset-password", new { newPassword = NewPassword })).Status);
    }
}
