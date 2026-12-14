using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using AiPos.Application.Common;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Integrations;

public sealed record IntegrationFieldDto(string Key, string Label, bool Secret, bool Required, string? Default, string? Help, string? Value, bool HasValue);

public sealed record IntegrationDto(IntegrationProvider Provider, string Name, string Category, string Description, bool IsConfigured, bool IsEnabled,
    bool IsSandbox, IReadOnlyList<IntegrationFieldDto> Fields, DateTime? LastSuccessAt, DateTime? LastErrorAt, string? LastError);

/// <summary>Secrets: leave a key out (or null) to keep it, send "" to remove it.</summary>
public sealed record SaveIntegrationRequest(bool IsEnabled, bool IsSandbox, Dictionary<string, string>? Settings, Dictionary<string, string?>? Secrets);

public sealed record TestIntegrationRequest(string? To);
public sealed record TestIntegrationResultDto(bool Ok, string Message);

public sealed record IntegrationLogDto(Guid Id, string Provider, string Operation, string? RecordNumber, bool Success, int? StatusCode, int DurationMs,
    string? Error, DateTime CreatedAt);

/// <summary>Settings screen for integrations: one form per provider, built from <see cref="IntegrationStore.Catalog"/>.</summary>
public sealed class IntegrationAdminService(AppDbContext db, IntegrationStore store, IntegrationHttp http, WhatsAppSender whatsApp, SmsSender sms, EmailSender email)
{
    public async Task<IReadOnlyList<IntegrationDto>> ListAsync(CancellationToken ct)
    {
        var rows = await db.IntegrationConnections.AsNoTracking().ToListAsync(ct);
        return IntegrationStore.Catalog.Select(d => ToDto(d, rows.FirstOrDefault(r => r.Provider == d.Provider))).ToList();
    }

    public async Task<IntegrationDto> GetAsync(IntegrationProvider provider, CancellationToken ct)
        => ToDto(IntegrationStore.Describe(provider), await db.IntegrationConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Provider == provider, ct));

    public async Task<IntegrationDto> SaveAsync(IntegrationProvider provider, SaveIntegrationRequest r, CancellationToken ct)
    {
        await store.SaveAsync(provider, r.IsEnabled, r.IsSandbox, r.Settings, r.Secrets, ct);
        return await GetAsync(provider, ct);
    }

    private IntegrationDto ToDto(IntegrationDescriptor d, IntegrationConnection? e)
    {
        var resolved = e is null ? null : store.Resolve(e);
        return new IntegrationDto(d.Provider, d.Name, d.Category, d.Description, e is not null, e?.IsEnabled ?? false, e?.IsSandbox ?? true,
            d.Fields.Select(f => new IntegrationFieldDto(f.Key, f.Label, f.Secret, f.Required, f.Default, f.Help,
                f.Secret ? null : resolved?.Get(f.Key) ?? f.Default,
                f.Secret ? resolved?.Secret(f.Key) is not null : resolved?.Get(f.Key) is not null)).ToList(),
            e?.LastSuccessAt, e?.LastErrorAt, e?.LastError);
    }

    /// <summary>Checks the connection. For messaging, sends a real test message to <c>To</c>.</summary>
    public async Task<TestIntegrationResultDto> TestAsync(IntegrationProvider provider, TestIntegrationRequest r, CancellationToken ct)
    {
        var c = await store.GetAsync(provider, enabledOnly: false, ct) ?? throw new BadRequestException("Save the settings first.");
        TestIntegrationResultDto result;
        switch (provider)
        {
            case IntegrationProvider.WhatsApp:
            {
                if (string.IsNullOrWhiteSpace(r.To)) throw new BadRequestException("Enter a WhatsApp number to send a test message to.");
                var s = await whatsApp.SendTemplateAsync(c, r.To, c.Get("NotificationTemplate") ?? "aipos_alert", ["AiPos test", "WhatsApp is connected."], null, ct);
                result = new(s.Ok, s.Ok ? "Test message sent." : s.Error ?? "Failed");
                break;
            }
            case IntegrationProvider.Sms:
            {
                if (string.IsNullOrWhiteSpace(r.To)) throw new BadRequestException("Enter a mobile number to send a test SMS to.");
                var s = await sms.SendAsync(c, r.To, "AiPos test: SMS is connected.", null, ct);
                result = new(s.Ok, s.Ok ? "Test SMS sent." : s.Error ?? "Failed");
                break;
            }
            case IntegrationProvider.Email:
            {
                if (string.IsNullOrWhiteSpace(r.To)) throw new BadRequestException("Enter an email address for the test.");
                var s = await email.SendAsync(c, r.To, "AiPos test email", "Email is connected.", null, ct);
                await db.SaveChangesAsync(ct);
                result = new(s.Ok, s.Ok ? "Test email sent." : s.Error ?? "Failed");
                break;
            }
            case IntegrationProvider.WooCommerce:
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, c.Require("SiteUrl").TrimEnd('/') + "/wp-json/wc/v3/products?per_page=1");
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c.RequireSecret("ConsumerKey")}:{c.RequireSecret("ConsumerSecret")}")));
                var res = await http.SendAsync("WooCommerce", "test", req, null, null, false, ct);
                result = new(res.Success, res.Success ? "Connected to WooCommerce." : res.Error ?? "Failed");
                break;
            }
            case IntegrationProvider.Shopify:
            {
                var domain = c.Require("ShopDomain").Replace("https://", "").TrimEnd('/');
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://{domain}/admin/api/{c.Get("ApiVersion") ?? ShopifyClient.DefaultApiVersion}/graphql.json")
                {
                    Content = new StringContent(new JsonObject { ["query"] = "{ shop { name } }" }.ToJsonString(), Encoding.UTF8, "application/json")
                };
                req.Headers.Add("X-Shopify-Access-Token", c.RequireSecret("AccessToken"));
                var res = await http.SendAsync("Shopify", "test", req, null, null, false, ct);
                var name = res.Success ? JsonNode.Parse(res.Body)?["data"]?["shop"]?["name"]?.GetValue<string>() : null;
                result = new(name is not null, name is not null ? $"Connected to {name}." : res.Error ?? "Shopify did not return the shop.");
                break;
            }
            default:
            {
                // FBR and wallets have no harmless test call: check that every required setting is present.
                var d = IntegrationStore.Describe(provider);
                var missing = d.Fields.Where(f => f.Required && (f.Secret ? c.Secret(f.Key) is null : c.Get(f.Key) is null)).Select(f => f.Label).ToList();
                result = missing.Count == 0
                    ? new(true, provider == IntegrationProvider.Fbr ? "Settings complete. Make one sale and check Integrations → FBR for the invoice number." : "Settings complete. Try a small real payment in the sandbox.")
                    : new(false, "Missing: " + string.Join(", ", missing));
                break;
            }
        }
        await store.MarkAsync(provider, result.Ok, result.Ok ? null : result.Message, ct);
        return result;
    }

    public async Task<IReadOnlyList<IntegrationLogDto>> LogsAsync(string? provider, bool failedOnly, int take, CancellationToken ct)
        => await db.IntegrationLogs.AsNoTracking().Where(l => (provider == null || l.Provider == provider) && (!failedOnly || !l.Success))
            .OrderByDescending(l => l.CreatedAt).Take(Math.Clamp(take, 1, 500))
            .Select(l => new IntegrationLogDto(l.Id, l.Provider, l.Operation, l.RecordNumber, l.Success, l.StatusCode, l.DurationMs, l.Error, l.CreatedAt))
            .ToListAsync(ct);
}
