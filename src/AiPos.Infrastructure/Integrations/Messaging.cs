using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Pos;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace AiPos.Infrastructure.Integrations;

public sealed record SendResult(bool Ok, string? Error, bool Permanent = false);

/// <summary>WhatsApp Cloud API: template messages (needed outside the 24-hour customer-service window).</summary>
public sealed class WhatsAppSender(IntegrationHttp http)
{
    public const string DefaultApiVersion = "v26.0";

    public async Task<SendResult> SendTemplateAsync(ResolvedConnection c, string to, string template, IReadOnlyList<string> parameters,
        Guid? recordId, CancellationToken ct)
    {
        var phone = PhoneNumbers.ToInternational(to);
        if (phone is null) return new SendResult(false, $"'{to}' is not a valid mobile number.", Permanent: true);

        var body = new JsonObject
        {
            ["messaging_product"] = "whatsapp",
            ["to"] = phone,
            ["type"] = "template",
            ["template"] = new JsonObject
            {
                ["name"] = template,
                ["language"] = new JsonObject { ["code"] = c.Get("TemplateLanguage") ?? "en" },
                ["components"] = parameters.Count == 0 ? new JsonArray() : new JsonArray(new JsonObject
                {
                    ["type"] = "body",
                    // WhatsApp rejects new lines and long runs of spaces inside template variables.
                    ["parameters"] = new JsonArray(parameters.Select(p => (JsonNode?)new JsonObject
                    {
                        ["type"] = "text", ["text"] = Clean(p)
                    }).ToArray())
                })
            }
        };
        var url = $"https://graph.facebook.com/{c.Get("ApiVersion") ?? DefaultApiVersion}/{Uri.EscapeDataString(c.Require("PhoneNumberId"))}/messages";
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.RequireSecret("AccessToken"));
        var r = await http.SendAsync("WhatsApp", "send-template", req, recordId, template, allowPrivateHost: false, ct, $"to {phone}, template {template}");
        return r.Success ? new SendResult(true, null) : new SendResult(false, Error(r), Permanent: r.StatusCode is 400 or 401 or 403);
    }

    private static string Clean(string s)
    {
        var t = string.Join(" ", s.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        while (t.Contains("    ")) t = t.Replace("    ", "   ");
        return t.Length > 1000 ? t[..1000] : t;
    }

    private static string Error(IntegrationHttp.Result r)
    {
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m)) return $"WhatsApp: {m.GetString()}";
        }
        catch (JsonException) { }
        return r.Error ?? "WhatsApp error";
    }
}

/// <summary>Any HTTP SMS gateway, configured with a URL/body template.</summary>
public sealed class SmsSender(IntegrationHttp http)
{
    public async Task<SendResult> SendAsync(ResolvedConnection c, string to, string message, Guid? recordId, CancellationToken ct)
    {
        var phone = PhoneNumbers.ToInternational(to);
        if (phone is null) return new SendResult(false, $"'{to}' is not a valid mobile number.", Permanent: true);
        var text = message.Length > 600 ? message[..600] : message;
        string Fill(string template, bool encode) => template
            .Replace("{to}", encode ? Uri.EscapeDataString(phone) : phone)
            .Replace("{message}", encode ? Uri.EscapeDataString(text) : JsonEncodedText.Encode(text).ToString())
            .Replace("{sender}", encode ? Uri.EscapeDataString(c.Get("Sender") ?? "") : c.Get("Sender") ?? "")
            .Replace("{apiKey}", encode ? Uri.EscapeDataString(c.Secret("ApiKey") ?? "") : c.Secret("ApiKey") ?? "");

        var method = (c.Get("Method") ?? "GET").Equals("POST", StringComparison.OrdinalIgnoreCase) ? HttpMethod.Post : HttpMethod.Get;
        using var req = new HttpRequestMessage(method, Fill(c.Require("Url"), encode: true));
        if (method == HttpMethod.Post && c.Get("BodyTemplate") is { } body)
            req.Content = new StringContent(Fill(body, encode: (c.Get("ContentType") ?? "").Contains("form")), Encoding.UTF8, c.Get("ContentType") ?? "application/json");

        var r = await http.SendAsync("SMS", "send", req, recordId, null, allowPrivateHost: false, ct, $"to {phone}");
        var ok = r.Success && (c.Get("SuccessContains") is not { } must || r.Body.Contains(must, StringComparison.OrdinalIgnoreCase));
        return ok ? new SendResult(true, null) : new SendResult(false, r.Error ?? IntegrationHttp.Cut(r.Body, 200));
    }
}

public sealed class EmailSender(AppDbContext db, ILogger<EmailSender> log)
{
    public async Task<SendResult> SendAsync(ResolvedConnection c, string to, string subject, string body, Guid? recordId, CancellationToken ct,
        (string Name, byte[] Content, string ContentType)? attachment = null)
    {
        var started = DateTime.UtcNow;
        try
        {
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(c.Get("FromName") ?? "AiPos", c.Require("FromAddress")));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = subject;
            var builder = new BodyBuilder { TextBody = body };
            if (attachment is { } a) builder.Attachments.Add(a.Name, a.Content, ContentType.Parse(a.ContentType));
            message.Body = builder.ToMessageBody();

            using var smtp = new SmtpClient { Timeout = 20000 };
            var port = int.TryParse(c.Get("Port"), out var p) ? p : 587;
            await smtp.ConnectAsync(c.Require("Host"), port, c.Flag("UseSsl", true) ? (port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls) : SecureSocketOptions.None, ct);
            if (c.Get("UserName") is { } user) await smtp.AuthenticateAsync(user, c.Secret("Password") ?? "", ct);
            await smtp.SendAsync(message, ct);
            await smtp.DisconnectAsync(true, ct);
            Log(true, null);
            return new SendResult(true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Email to {To} failed", to);
            Log(false, ex.Message);
            return new SendResult(false, ex.Message, Permanent: ex is ParseException);
        }

        void Log(bool ok, string? error) => db.IntegrationLogs.Add(new IntegrationLog
        {
            Id = Guid.NewGuid(), Provider = "Email", Operation = "send", RecordId = recordId, Success = ok,
            DurationMs = (int)(DateTime.UtcNow - started).TotalMilliseconds, Request = $"to {to}: {subject}", Error = IntegrationHttp.Cut(error, 1000)
        });
    }
}

public static class PhoneNumbers
{
    /// <summary>Pakistani numbers to international digits: 03001234567 / +92 300 1234567 → 923001234567. Others kept if they look international.</summary>
    public static string? ToInternational(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var digits = new string(input.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("0092")) digits = digits[2..];
        if (digits.Length == 11 && digits.StartsWith("03")) digits = "92" + digits[1..];
        if (digits.Length == 10 && digits.StartsWith('3')) digits = "92" + digits;
        return digits.Length is >= 10 and <= 15 ? digits : null;
    }
}

/// <summary>
/// Sends queued outbound notifications (staff alerts, approvals, briefings, scheduled reports, customer receipts and
/// reminders) over WhatsApp, SMS or email. Up to 5 attempts with back-off; unconfigured channels are marked so.
/// </summary>
public sealed class MessageDispatcher(AppDbContext db, IntegrationStore store, WhatsAppSender whatsApp, SmsSender sms, EmailSender email)
{
    public const int MaxAttempts = 5;

    public async Task<int> SendPendingAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var list = await db.Notifications.Where(n => ids.Contains(n.Id) && n.DeliveryStatus == DeliveryStatus.Pending).ToListAsync(ct);
        var connections = new Dictionary<IntegrationProvider, ResolvedConnection?>();
        async Task<ResolvedConnection?> Conn(IntegrationProvider p)
        {
            if (!connections.TryGetValue(p, out var c)) connections[p] = c = await store.GetAsync(p, enabledOnly: true, ct);
            return c;
        }

        var sent = 0;
        foreach (var n in list)
        {
            var provider = n.Channel switch
            {
                NotificationChannel.WhatsApp => IntegrationProvider.WhatsApp,
                NotificationChannel.Sms => IntegrationProvider.Sms,
                NotificationChannel.Email => IntegrationProvider.Email,
                _ => (IntegrationProvider?)null
            };
            var c = provider is { } p ? await Conn(p) : null;
            if (c is null || string.IsNullOrWhiteSpace(n.Recipient))
            {
                n.DeliveryStatus = DeliveryStatus.NotConfigured;
                n.DeliveryError = c is null ? $"{n.Channel} is not set up." : "No phone or email.";
                continue;
            }

            n.DeliveryAttempts++;
            var result = n.Channel switch
            {
                NotificationChannel.WhatsApp => await whatsApp.SendTemplateAsync(c, n.Recipient,
                    n.TemplateName ?? c.Get("NotificationTemplate") ?? "aipos_alert",
                    n.TemplateParamsJson is { } tp ? JsonSerializer.Deserialize<List<string>>(tp) ?? new List<string>() : new List<string> { n.Title, n.Body }, n.Id, ct),
                NotificationChannel.Sms => await sms.SendAsync(c, n.Recipient, $"{n.Title}: {n.Body}", n.Id, ct),
                _ => await email.SendAsync(c, n.Recipient, n.Title, n.Body + (n.Link is null ? "" : $"\n\n{n.Link}"), n.Id, ct)
            };
            if (result.Ok)
            {
                n.DeliveryStatus = DeliveryStatus.Sent;
                n.SentAt = DateTime.UtcNow;
                n.DeliveryError = null;
                sent++;
            }
            else
            {
                n.DeliveryError = IntegrationHttp.Cut(result.Error, 500);
                if (result.Permanent || n.DeliveryAttempts >= MaxAttempts) n.DeliveryStatus = DeliveryStatus.Failed;
            }
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }
}

public sealed record SendReceiptRequest(NotificationChannel Channel, string? To);
public sealed record CreditReminderResultDto(int Queued, int SkippedNoPhone);

/// <summary>Customer-facing messages: digital receipts and credit (udhaar) reminders.</summary>
public sealed class CustomerMessaging(AppDbContext db, ICurrentUser me, IStoreAccess storeAccess, ReceiptService receipts, IntegrationStore store)
{
    public async Task SendReceiptAsync(Guid saleId, SendReceiptRequest r, CancellationToken ct)
    {
        var sale = await db.Sales.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == saleId, ct) ?? throw new NotFoundException("Sale", saleId);
        await storeAccess.EnsureCanAccessAsync(sale.StoreId, ct);
        var to = r.To ?? (r.Channel == NotificationChannel.Email ? sale.Customer?.Email : sale.Customer?.Phone);
        if (string.IsNullOrWhiteSpace(to)) throw new BadRequestException("Enter the customer's phone number or email.");
        var provider = r.Channel switch
        {
            NotificationChannel.WhatsApp => IntegrationProvider.WhatsApp,
            NotificationChannel.Sms => IntegrationProvider.Sms,
            NotificationChannel.Email => IntegrationProvider.Email,
            _ => throw new BadRequestException("Choose WhatsApp, SMS or email.")
        };
        var c = await store.GetAsync(provider, enabledOnly: true, ct) ?? throw new BadRequestException($"{provider} is not set up.");

        var receipt = await receipts.BuildAsync(saleId, countPrint: false, ct);
        var total = receipt.Total.ToString("N2", CultureInfo.InvariantCulture);
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(), Channel = r.Channel, Recipient = to.Trim(), DeliveryStatus = DeliveryStatus.Pending, Entity = "Sale", RecordId = saleId,
            Title = $"{receipt.BusinessName} receipt {receipt.Number}",
            Body = r.Channel == NotificationChannel.Sms ? $"Thank you for shopping at {receipt.StoreName}. Bill {receipt.Number}, total {receipt.Currency} {total}."
                : Trim(ReceiptService.RenderText(receipt, 40), 2000),
            TemplateName = r.Channel == NotificationChannel.WhatsApp ? c.Get("ReceiptTemplate") ?? "aipos_receipt" : null,
            TemplateParamsJson = r.Channel == NotificationChannel.WhatsApp ? JsonSerializer.Serialize(new[] { receipt.BusinessName, receipt.Number, $"{receipt.Currency} {total}" }) : null
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Queues a reminder to every customer owing at least <paramref name="minBalance"/> (WhatsApp, else SMS).</summary>
    public async Task<CreditReminderResultDto> QueueCreditRemindersAsync(decimal minBalance, NotificationChannel channel, CancellationToken ct)
    {
        if (channel is not (NotificationChannel.WhatsApp or NotificationChannel.Sms)) throw new BadRequestException("Reminders go by WhatsApp or SMS.");
        var c = await store.GetAsync(channel == NotificationChannel.WhatsApp ? IntegrationProvider.WhatsApp : IntegrationProvider.Sms, true, ct)
                ?? throw new BadRequestException($"{channel} is not set up.");
        var shop = await db.Tenants.AsNoTracking().Where(t => t.Id == me.TenantId).Select(t => new { t.Name, t.CurrencyCode }).FirstAsync(ct);
        var debtors = await db.Customers.AsNoTracking().Where(x => x.Balance >= minBalance && x.Balance > 0).Select(x => new { x.Id, x.Name, x.Phone, x.Balance }).ToListAsync(ct);
        int queued = 0, skipped = 0;
        foreach (var d in debtors)
        {
            if (PhoneNumbers.ToInternational(d.Phone) is null) { skipped++; continue; }
            var amount = $"{shop.CurrencyCode} {d.Balance.ToString("N0", CultureInfo.InvariantCulture)}";
            db.Notifications.Add(new Notification
            {
                Id = Guid.NewGuid(), Channel = channel, Recipient = d.Phone, DeliveryStatus = DeliveryStatus.Pending, Entity = "Customer", RecordId = d.Id,
                Title = $"{shop.Name}: payment reminder",
                Body = $"Dear {d.Name}, your balance at {shop.Name} is {amount}. Please clear it at your convenience. Thank you!",
                TemplateName = channel == NotificationChannel.WhatsApp ? c.Get("ReminderTemplate") ?? "aipos_credit_reminder" : null,
                TemplateParamsJson = channel == NotificationChannel.WhatsApp ? JsonSerializer.Serialize(new[] { d.Name, shop.Name, amount }) : null
            });
            queued++;
        }
        await db.SaveChangesAsync(ct);
        return new CreditReminderResultDto(queued, skipped);
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}
