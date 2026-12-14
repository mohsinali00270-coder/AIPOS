using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AiPos.Tests;

/// <summary>
/// Acceptance criterion 12.3: tenant A can never read tenant B's data through the API. Runs against a real SQL Server
/// (set AIPOS_TEST_SQL to a connection string for an empty test database); skipped when it is not set.
/// </summary>
public sealed class TenantIsolationTests
{
    private static WebApplicationFactory<Program> Factory(string conn) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Testing");
        b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = conn,
            ["Seed:DemoTenant"] = "false",
            ["Jwt:Key"] = "test-key-test-key-test-key-test-key-1234",
            ["Workflows:WorkerEnabled"] = "false",
            ["Reporting:WorkerEnabled"] = "false",
            ["Forecasting:WorkerEnabled"] = "false",
            ["Integrations:WorkerEnabled"] = "false"
        }));
    });

    private static async Task<HttpClient> SignUpAsync(WebApplicationFactory<Program> f, string code)
    {
        var client = f.CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/register-tenant", new
        {
            tenantCode = code, businessName = $"Shop {code}", businessType = "Retail", ownerUsername = "owner", ownerFullName = "Owner",
            password = "Owner@12345", firstStoreName = "Main"
        });
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    [SkippableFact]
    public async Task Tenant_cannot_read_another_tenants_customers()
    {
        var conn = Environment.GetEnvironmentVariable("AIPOS_TEST_SQL");
        Skip.If(string.IsNullOrWhiteSpace(conn), "Set AIPOS_TEST_SQL to run database tests.");
        await using var f = Factory(conn!);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var a = await SignUpAsync(f, $"ta-{suffix}");
        var b = await SignUpAsync(f, $"tb-{suffix}");

        var created = await a.PostAsJsonAsync("/api/customers", new { name = "Secret Customer", phone = "03001234567" });
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        // Direct read by id
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/api/customers/{id}")).StatusCode);
        // Search
        var list = await (await b.GetAsync("/api/customers?search=Secret")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Secret Customer", list);
        // Reports (semantic layer) only see the caller's tenant
        var report = await b.PostAsJsonAsync("/api/reports/query", new { dataset = "bills", measures = new[] { "bills" }, timeRange = new { preset = "all" } });
        report.EnsureSuccessStatusCode();
        // Owner A still sees it
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync($"/api/customers/{id}")).StatusCode);
    }

    [SkippableFact]
    public async Task Api_key_is_limited_to_its_tenant_and_role()
    {
        var conn = Environment.GetEnvironmentVariable("AIPOS_TEST_SQL");
        Skip.If(string.IsNullOrWhiteSpace(conn), "Set AIPOS_TEST_SQL to run database tests.");
        await using var f = Factory(conn!);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var a = await SignUpAsync(f, $"ka-{suffix}");
        var b = await SignUpAsync(f, $"kb-{suffix}");

        var created = await b.PostAsJsonAsync("/api/customers", new { name = "B Customer" });
        var bId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();

        var roles = await (await a.GetAsync("/api/roles")).Content.ReadFromJsonAsync<JsonElement>();
        var cashier = roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == "Cashier").GetProperty("id").GetString();
        var stores = await (await a.GetAsync("/api/stores")).Content.ReadFromJsonAsync<JsonElement>();
        var store = stores.EnumerateArray().First().GetProperty("id").GetString();
        var keyRes = await a.PostAsJsonAsync("/api/developer/api-keys", new { name = "test", roleId = cashier, storeIds = new[] { store } });
        keyRes.EnsureSuccessStatusCode();
        var key = (await keyRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("apiKey").GetString();

        var app = f.CreateClient();
        app.DefaultRequestHeaders.Add("X-Api-Key", key);
        Assert.Equal(HttpStatusCode.NotFound, (await app.GetAsync($"/api/customers/{bId}")).StatusCode);   // other tenant
        Assert.Equal(HttpStatusCode.Forbidden, (await app.GetAsync("/api/developer/api-keys")).StatusCode); // cashier role
        app.DefaultRequestHeaders.Remove("X-Api-Key");
        app.DefaultRequestHeaders.Add("X-Api-Key", key + "x");
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/api/customers")).StatusCode);
    }
}
