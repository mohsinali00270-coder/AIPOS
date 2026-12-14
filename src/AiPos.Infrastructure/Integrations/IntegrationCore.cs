using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Integrations;

/// <summary>A setting a provider needs. Secret ones are encrypted and never returned.</summary>
public sealed record IntegrationField(string Key, string Label, bool Secret = false, bool Required = false, string? Default = null, string? Help = null);

public sealed record IntegrationDescriptor(IntegrationProvider Provider, string Name, string Category, string Description, IReadOnlyList<IntegrationField> Fields);

/// <summary>A connection with its settings and decrypted secrets, ready to use.</summary>
public sealed class ResolvedConnection(IntegrationConnection entity, Dictionary<string, string> settings, Dictionary<string, string> secrets)
{
    public IntegrationConnection Entity { get; } = entity;
    public bool IsSandbox => Entity.IsSandbox;
    public string? Get(string key) => settings.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    public string Require(string key) => Get(key) ?? throw new BadRequestException($"{Entity.Provider}: setting '{key}' is missing.");
    public string? Secret(string key) => secrets.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    public string RequireSecret(string key) => Secret(key) ?? throw new BadRequestException($"{Entity.Provider}: secret '{key}' is missing.");
    public bool Flag(string key, bool fallback = false) => Get(key) is { } v ? v is "true" or "1" or "yes" : fallback;
    public Guid? GuidOf(string key) => Guid.TryParse(Get(key), out var g) ? g : null;
}

/// <summary>Stores integration settings per tenant; secrets are encrypted with Data Protection (same key ring as AI keys).</summary>
public sealed class IntegrationStore(AppDbContext db, IDataProtectionProvider protection)
{
    private const string Purpose = "AiPos.IntegrationSecrets.v1";

    public static readonly IReadOnlyList<IntegrationDescriptor> Catalog =
    [
        new(IntegrationProvider.Fbr, "FBR POS integration", "Tax",
            "Reports every sale and return to FBR in real time and prints the FBR invoice number and QR code on the receipt (Tier-1 retailers).",
            [
                new("Mode", "Connection", Default: "cloud", Help: "cloud = FBR web API with a bearer token; local = FBR fiscal component (Windows service) on the shop network"),
                new("ProductionUrl", "Production URL", Default: FbrClient.DefaultProductionUrl, Help: "Check against FBR's current technical specification"),
                new("SandboxUrl", "Sandbox URL", Default: FbrClient.DefaultSandboxUrl),
                new("LocalUrl", "Fiscal component URL", Default: FbrClient.DefaultLocalUrl),
                new("PosIds", "POS ID per store", Required: true, Help: "Store code = FBR POS ID, separated by semicolons, e.g. LHR01=123456;KHI01=654321"),
                new("PctCodeField", "Custom field with the PCT code", Default: "pct_code", Help: "Product custom field holding the Pakistan Customs Tariff code"),
                new("DefaultPctCode", "Default PCT code", Default: "11001010"),
                new("PostReturns", "Report returns as credit notes", Default: "true"),
                new("Token", "Bearer token", Secret: true, Help: "Issued by FBR/PRAL for cloud mode")
            ]),
        new(IntegrationProvider.WhatsApp, "WhatsApp Business (Cloud API)", "Messaging",
            "Sends digital receipts, credit reminders, approvals, alerts and the daily briefing on WhatsApp using approved message templates.",
            [
                new("PhoneNumberId", "Phone number ID", Required: true),
                new("ApiVersion", "Graph API version", Default: WhatsAppSender.DefaultApiVersion),
                new("NotificationTemplate", "Template for staff alerts", Default: "aipos_alert", Help: "Utility template with 2 body variables: {{1}} title, {{2}} message"),
                new("ReceiptTemplate", "Template for receipts", Default: "aipos_receipt", Help: "3 variables: shop, bill number, total"),
                new("ReminderTemplate", "Template for credit reminders", Default: "aipos_credit_reminder", Help: "3 variables: customer, shop, amount due"),
                new("TemplateLanguage", "Template language", Default: "en"),
                new("AccessToken", "Access token", Secret: true, Required: true, Help: "System-user permanent token")
            ]),
        new(IntegrationProvider.Sms, "SMS gateway", "Messaging",
            "Any HTTP SMS gateway (Pakistani or international). Placeholders: {to} {message} {sender} {apiKey}.",
            [
                new("Url", "Request URL", Required: true, Help: "e.g. https://api.example.pk/send?key={apiKey}&to={to}&from={sender}&text={message}"),
                new("Method", "HTTP method", Default: "GET"),
                new("BodyTemplate", "POST body (optional)", Help: "JSON or form body with the same placeholders"),
                new("ContentType", "POST content type", Default: "application/json"),
                new("Sender", "Sender ID / mask"),
                new("SuccessContains", "Response must contain (optional)"),
                new("ApiKey", "API key", Secret: true)
            ]),
        new(IntegrationProvider.Email, "Email (SMTP)", "Messaging", "Sends reports, receipts and alerts by email through any SMTP server (Gmail, Microsoft 365, SendGrid SMTP...).",
            [
                new("Host", "SMTP host", Required: true),
                new("Port", "Port", Default: "587"),
                new("UseSsl", "Use TLS", Default: "true"),
                new("FromAddress", "From address", Required: true),
                new("FromName", "From name", Default: "AiPos"),
                new("UserName", "User name"),
                new("Password", "Password", Secret: true)
            ]),
        new(IntegrationProvider.JazzCash, "JazzCash mobile wallet", "Payments",
            "Charge a customer's JazzCash wallet from the register: the customer approves on their phone. (REST API v2.0, mobile account.)",
            [
                new("MerchantId", "Merchant ID", Required: true),
                new("ProductionUrl", "Production base URL", Default: "https://payments.jazzcash.com.pk"),
                new("SandboxUrl", "Sandbox base URL", Default: "https://sandbox.jazzcash.com.pk"),
                new("Password", "API password (pp_Password)", Secret: true, Required: true),
                new("IntegritySalt", "Integrity salt", Secret: true, Required: true)
            ]),
        new(IntegrationProvider.Easypaisa, "Easypaisa mobile account", "Payments",
            "Charge a customer's Easypaisa account from the register: the customer approves on their phone.",
            [
                new("StoreId", "Easypaisa store ID", Required: true),
                new("UserName", "API user name", Required: true),
                new("ProductionUrl", "Production base URL", Default: "https://easypay.easypaisa.com.pk"),
                new("SandboxUrl", "Sandbox base URL", Default: "https://easypaystg.easypaisa.com.pk"),
                new("Email", "Merchant email"),
                new("Password", "API password", Secret: true, Required: true)
            ]),
        new(IntegrationProvider.WooCommerce, "WooCommerce", "E-commerce",
            "Keeps stock (and optionally prices) in your WooCommerce shop in step with the POS, and imports online orders as sales.",
            [
                new("SiteUrl", "Shop URL", Required: true, Help: "https://yourshop.pk"),
                new("StoreId", "POS store that fulfils online orders", Required: true),
                new("RegisterId", "Register for online sales", Required: true, Help: "Create a register called 'Online'"),
                new("PushStock", "Send stock levels", Default: "true"),
                new("PushPrices", "Send prices", Default: "false"),
                new("ImportOrders", "Import orders", Default: "true"),
                new("OrderStatuses", "Order statuses to import", Default: "processing,completed"),
                new("ConsumerKey", "Consumer key", Secret: true, Required: true),
                new("ConsumerSecret", "Consumer secret", Secret: true, Required: true)
            ]),
        new(IntegrationProvider.Shopify, "Shopify", "E-commerce",
            "Keeps Shopify inventory (and optionally prices) in step with the POS and imports paid orders as sales (GraphQL Admin API).",
            [
                new("ShopDomain", "Shop domain", Required: true, Help: "yourshop.myshopify.com"),
                new("ApiVersion", "Admin API version", Default: ShopifyClient.DefaultApiVersion),
                new("LocationId", "Shopify location ID", Required: true, Help: "gid://shopify/Location/..."),
                new("StoreId", "POS store that fulfils online orders", Required: true),
                new("RegisterId", "Register for online sales", Required: true),
                new("PushStock", "Send stock levels", Default: "true"),
                new("PushPrices", "Send prices", Default: "false"),
                new("ImportOrders", "Import paid orders", Default: "true"),
                new("AccessToken", "Admin API access token", Secret: true, Required: true)
            ])
    ];

    public static IntegrationDescriptor Describe(IntegrationProvider p) => Catalog.First(c => c.Provider == p);

    public async Task<ResolvedConnection?> GetAsync(IntegrationProvider provider, bool enabledOnly, CancellationToken ct)
    {
        var e = await db.IntegrationConnections.FirstOrDefaultAsync(c => c.Provider == provider, ct);
        if (e is null || (enabledOnly && !e.IsEnabled)) return null;
        return Resolve(e);
    }

    public ResolvedConnection Resolve(IntegrationConnection e)
    {
        var settings = Describe(e.Provider).Fields.Where(f => !f.Secret && f.Default is not null).ToDictionary(f => f.Key, f => f.Default!);
        foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, string>>(e.SettingsJson) ?? new Dictionary<string, string>()) settings[k] = v;
        var secrets = new Dictionary<string, string>();
        if (e.EncryptedSecrets is not null)
        {
            try { secrets = JsonSerializer.Deserialize<Dictionary<string, string>>(protection.CreateProtector(Purpose).Unprotect(e.EncryptedSecrets)) ?? new Dictionary<string, string>(); }
            catch (CryptographicException) { /* key ring changed: secrets must be entered again */ }
        }
        return new ResolvedConnection(e, settings, secrets);
    }

    /// <summary>Settings replace the old ones; secrets: null value = keep, "" = remove.</summary>
    public async Task<IntegrationConnection> SaveAsync(IntegrationProvider provider, bool enabled, bool sandbox,
        Dictionary<string, string>? settings, Dictionary<string, string?>? secrets, CancellationToken ct)
    {
        var d = Describe(provider);
        var e = await db.IntegrationConnections.FirstOrDefaultAsync(c => c.Provider == provider, ct);
        if (e is null) db.IntegrationConnections.Add(e = new IntegrationConnection { Id = Guid.NewGuid(), Provider = provider });

        var clean = (settings ?? new Dictionary<string, string>()).Where(kv => d.Fields.Any(f => f.Key == kv.Key && !f.Secret))
            .ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
        var current = new Dictionary<string, string>();
        if (e.EncryptedSecrets is not null)
        {
            var existing = Resolve(e);
            foreach (var f in d.Fields.Where(f => f.Secret))
                if (existing.Secret(f.Key) is { } value) current[f.Key] = value;
        }
        foreach (var (k, v) in secrets ?? new Dictionary<string, string?>())
        {
            if (!d.Fields.Any(f => f.Key == k && f.Secret)) continue;
            if (v is null) continue;
            if (v.Length == 0) current.Remove(k); else current[k] = v.Trim();
        }

        if (enabled)
        {
            var merged = Resolve(new IntegrationConnection { Provider = provider, SettingsJson = JsonSerializer.Serialize(clean) });
            foreach (var f in d.Fields.Where(f => f.Required))
                if (f.Secret ? !current.ContainsKey(f.Key) : merged.Get(f.Key) is null)
                    throw new BadRequestException($"{d.Name}: '{f.Label}' is required.");
        }

        e.IsEnabled = enabled;
        e.IsSandbox = sandbox;
        e.SettingsJson = JsonSerializer.Serialize(clean);
        e.EncryptedSecrets = current.Count == 0 ? null : protection.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(current));
        await db.SaveChangesAsync(ct);
        return e;
    }

    public async Task MarkAsync(IntegrationProvider provider, bool success, string? error, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var cut = error is { Length: > 1000 } ? error[..1000] : error;
        if (success)
            await db.IntegrationConnections.Where(c => c.Provider == provider).ExecuteUpdateAsync(u => u.SetProperty(c => c.LastSuccessAt, now), ct);
        else
            await db.IntegrationConnections.Where(c => c.Provider == provider)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.LastErrorAt, now).SetProperty(c => c.LastError, cut), ct);
    }

    public string ProtectValue(string value) => protection.CreateProtector(Purpose).Protect(value);
    public string UnprotectValue(string value) => protection.CreateProtector(Purpose).Unprotect(value);
}

/// <summary>Outbound HTTP for integrations: SSRF guard for user-entered hosts, timing, and an IntegrationLog row per call.</summary>
public sealed class IntegrationHttp(AppDbContext db, IHttpClientFactory http, IConfiguration config, ILogger<IntegrationHttp> log)
{
    public sealed record Result(bool Success, int? StatusCode, string Body, string? Error);

    public async Task<Result> SendAsync(string provider, string operation, HttpRequestMessage request, Guid? recordId, string? recordNumber,
        bool allowPrivateHost, CancellationToken ct, string? requestForLog = null)
    {
        var sw = Stopwatch.StartNew();
        Result result;
        try
        {
            if (!allowPrivateHost && !config.GetValue("Integrations:AllowPrivateHosts", false) && !await NetworkGuard.IsPublicHostAsync(request.RequestUri!.Host, ct))
                result = new Result(false, null, "", "The address points to a private network and is blocked.");
            else
            {
                using var response = await http.CreateClient("integrations").SendAsync(request, ct);
                var body = await response.Content.ReadAsStringAsync(ct);
                result = new Result(response.IsSuccessStatusCode, (int)response.StatusCode, body, response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode}");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SocketException or UriFormatException)
        {
            result = new Result(false, null, "", ex is TaskCanceledException && !ct.IsCancellationRequested ? "Timed out" : ex.Message);
        }

        try
        {
            db.IntegrationLogs.Add(new IntegrationLog
            {
                Id = Guid.NewGuid(), Provider = provider, Operation = operation, RecordId = recordId, RecordNumber = recordNumber, Success = result.Success,
                StatusCode = result.StatusCode, DurationMs = (int)sw.ElapsedMilliseconds, Request = Cut(requestForLog, 4000), Response = Cut(result.Body, 4000),
                Error = Cut(result.Error, 1000)
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) { log.LogWarning(ex, "Could not write integration log"); }
        return result;
    }

    public static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

public static class NetworkGuard
{
    /// <summary>False for loopback, private, link-local and carrier-grade NAT addresses (SSRF protection).</summary>
    public static async Task<bool> IsPublicHostAsync(string host, CancellationToken ct)
    {
        IPAddress[] addresses;
        try { addresses = IPAddress.TryParse(host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException) { return false; }
        return addresses.Length > 0 && addresses.All(a =>
        {
            if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal) return false;
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (a.AddressFamily != AddressFamily.InterNetwork) return true;
            var b = a.GetAddressBytes();
            return !(b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
        });
    }
}

/// <summary>
/// Raises integration events from business actions (called by the workflow trigger, so every place that starts
/// workflows also feeds webhooks, FBR and online shops). Rows are written to the outbox; a worker delivers them.
/// </summary>
public sealed class IntegrationEvents(AppDbContext db, ILogger<IntegrationEvents> log)
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["Sale.Completed"] = "sale.completed",
        ["Return.Created"] = "return.created",
        ["Stock.BelowReorder"] = "stock.low",
        ["GoodsReceipt.Completed"] = "goods.received",
        ["StockTransfer.Created"] = "transfer.created",
        ["StockTransfer.Completed"] = "transfer.received",
        ["StockAdjustment.Submitted"] = "stock_adjustment.submitted",
        ["StockCount.Submitted"] = "stock_count.submitted",
        ["PurchaseOrder.Submitted"] = "purchase_order.submitted"
    };


    public static IReadOnlyCollection<string> EventNames => Names.Values.Append("approval.requested").Append("approval.decided").Distinct().ToList();

    public static string? NameFor(string entity, WorkflowTrigger trigger) => Names.GetValueOrDefault($"{entity}.{trigger}");

    /// <summary>Adds an outbox row; saved with the caller's next SaveChanges unless <paramref name="save"/> is true.</summary>
    public async Task RaiseAsync(string eventName, Guid? recordId, string? recordNumber, IDictionary<string, object?> data, bool save, CancellationToken ct)
    {
        try
        {
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(), Type = "event", EventName = eventName, RecordId = recordId, Status = OutboxStatus.Pending, NextAttemptAt = DateTime.UtcNow,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    @event = eventName, recordId, recordNumber, occurredAt = DateTime.UtcNow,
                    data = data.Where(k => !k.Key.StartsWith('_')).ToDictionary(k => k.Key, k => k.Value)
                })
            });
            if (save) await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Could not queue integration event {Event}", eventName);
        }
    }
}

/// <summary>Hidden users that API keys and integrations act as (so permissions, store access and audit work unchanged).</summary>
public sealed class ServiceAccounts(AppDbContext db, IPasswordHasher hasher)
{
    public async Task<AppUser> CreateAsync(string username, string fullName, Guid? roleId, IEnumerable<Guid>? storeIds, CancellationToken ct)
    {
        var name = username.Length > 50 ? username[..50] : username;
        var i = 1;
        while (await db.Users.AnyAsync(u => u.Username == name, ct)) name = $"{username}.{++i}";
        var user = new AppUser
        {
            Id = Guid.NewGuid(), Username = name, FullName = fullName, IsServiceAccount = true, IsActive = true,
            PasswordHash = hasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))) // unknown to anyone
        };
        db.Users.Add(user);
        if (roleId is Guid r) db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = r });
        foreach (var s in storeIds ?? Enumerable.Empty<Guid>()) db.UserStores.Add(new UserStore { UserId = user.Id, StoreId = s });
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>One service user per integration (e.g. "online.woocommerce") with no role: it only owns imported sales.</summary>
    public async Task<AppUser> ForIntegrationAsync(IntegrationProvider provider, CancellationToken ct)
    {
        var username = $"online.{provider.ToString().ToLowerInvariant()}";
        return await db.Users.FirstOrDefaultAsync(u => u.Username == username && u.IsServiceAccount, ct)
               ?? await CreateAsync(username, $"{provider} online orders", null, null, ct);
    }

    public static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
