using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Integrations;

public sealed record StartWalletPaymentRequest(
    IntegrationProvider Provider,
    [Required] Guid StoreId,
    Guid? RegisterId,
    [Range(1, 1_000_000)] decimal Amount,
    [Required, StringLength(20)] string MobileNumber,
    [StringLength(6, MinimumLength = 6)] string? CnicLast6,
    [StringLength(100)] string? Description);

public sealed record WalletPaymentDto(Guid Id, IntegrationProvider Provider, decimal Amount, string MobileNumber, string TxnRef, WalletPaymentStatus Status,
    string? ProviderCode, string? Message, string? ProviderTxnId, DateTime CreatedAt, DateTime? CompletedAt);

/// <summary>
/// Mobile-wallet payments at the register (9.3). The cashier enters the customer's number; the customer approves on
/// their phone. When the status is Succeeded the register adds a MobileWallet payment with Reference = TxnRef.
/// Response codes follow the providers' merchant guides: verify them in the sandbox before going live.
/// </summary>
public sealed class WalletPaymentService(AppDbContext db, ICurrentUser me, IStoreAccess storeAccess, IntegrationStore store, IHttpClientFactory httpFactory)
{
    public async Task<WalletPaymentDto> StartAsync(StartWalletPaymentRequest r, CancellationToken ct)
    {
        await storeAccess.EnsureCanAccessAsync(r.StoreId, ct);
        if (r.Provider is not (IntegrationProvider.JazzCash or IntegrationProvider.Easypaisa)) throw new BadRequestException("Choose JazzCash or Easypaisa.");
        var c = await store.GetAsync(r.Provider, enabledOnly: true, ct) ?? throw new BadRequestException($"{r.Provider} is not set up.");
        var mobile = LocalMobile(r.MobileNumber) ?? throw new BadRequestException("Enter a mobile number like 03001234567.");
        if (r.Provider == IntegrationProvider.JazzCash && r.CnicLast6 is null) throw new BadRequestException("JazzCash needs the last 6 digits of the customer's CNIC.");

        var p = new WalletPayment
        {
            Id = Guid.NewGuid(), Provider = r.Provider, StoreId = r.StoreId, RegisterId = r.RegisterId, Amount = Math.Round(r.Amount, 2), MobileNumber = mobile,
            TxnRef = $"T{DateTime.UtcNow:yyyyMMddHHmmss}{RandomNumberGenerator.GetInt32(1000, 9999)}", Status = WalletPaymentStatus.Pending,
            CreatedByName = me.UserName ?? "register"
        };
        db.WalletPayments.Add(p);
        await db.SaveChangesAsync(ct);

        var (code, message, txnId, status) = r.Provider == IntegrationProvider.JazzCash
            ? await JazzCashChargeAsync(c, p, r.CnicLast6!, r.Description, ct)
            : await EasypaisaChargeAsync(c, p, ct);
        Apply(p, code, message, txnId, status);
        await db.SaveChangesAsync(ct);
        return ToDto(p);
    }

    public async Task<WalletPaymentDto> GetAsync(Guid id, bool refresh, CancellationToken ct)
    {
        var p = await db.WalletPayments.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Wallet payment", id);
        await storeAccess.EnsureCanAccessAsync(p.StoreId, ct);
        if (refresh && p.Status == WalletPaymentStatus.Pending)
        {
            if (DateTime.UtcNow - p.CreatedAt > TimeSpan.FromMinutes(15)) p.Status = WalletPaymentStatus.Expired;
            else if (await store.GetAsync(p.Provider, enabledOnly: true, ct) is { } c)
            {
                var (code, message, txnId, status) = p.Provider == IntegrationProvider.JazzCash ? await JazzCashInquireAsync(c, p, ct) : await EasypaisaInquireAsync(c, p, ct);
                Apply(p, code, message, txnId, status);
            }
            await db.SaveChangesAsync(ct);
        }
        return ToDto(p);
    }

    private static void Apply(WalletPayment p, string? code, string? message, string? txnId, WalletPaymentStatus status)
    {
        p.ProviderCode = code;
        p.ProviderMessage = IntegrationHttp.Cut(message, 500);
        p.ProviderTxnId = txnId ?? p.ProviderTxnId;
        p.Status = status;
        if (status != WalletPaymentStatus.Pending) p.CompletedAt = DateTime.UtcNow;
    }

    // ------------------------------------------------------------------ JazzCash (REST API v2.0, mobile wallet)
    private async Task<(string?, string?, string?, WalletPaymentStatus)> JazzCashChargeAsync(ResolvedConnection c, WalletPayment p, string cnic6, string? description, CancellationToken ct)
    {
        var now = DateTime.UtcNow.AddHours(5); // JazzCash expects Pakistan time
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["pp_Language"] = "EN",
            ["pp_MerchantID"] = c.Require("MerchantId"),
            ["pp_SubMerchantID"] = "",
            ["pp_Password"] = c.RequireSecret("Password"),
            ["pp_BankID"] = "",
            ["pp_ProductID"] = "",
            ["pp_TxnRefNo"] = p.TxnRef,
            ["pp_Amount"] = ((long)Math.Round(p.Amount * 100)).ToString(CultureInfo.InvariantCulture), // paisa
            ["pp_TxnCurrency"] = "PKR",
            ["pp_TxnDateTime"] = now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            ["pp_BillReference"] = "billRef",
            ["pp_Description"] = string.IsNullOrWhiteSpace(description) ? "POS payment" : description,
            ["pp_TxnExpiryDateTime"] = now.AddHours(1).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            ["pp_MobileNumber"] = p.MobileNumber,
            ["pp_CNIC"] = cnic6,
            ["ppmpf_1"] = "", ["ppmpf_2"] = "", ["ppmpf_3"] = "", ["ppmpf_4"] = "", ["ppmpf_5"] = ""
        };
        fields["pp_SecureHash"] = JazzCashHash(fields, c.RequireSecret("IntegritySalt"));
        var doc = await PostJsonAsync(c, "JazzCash", "mwallet-charge", $"{Base(c)}/ApplicationAPI/API/2.0/Purchase/DoMWalletTransaction", fields, null, p, ct);
        var code = Str(doc, "pp_ResponseCode");
        var status = code switch
        {
            "000" => WalletPaymentStatus.Succeeded,
            "157" or "124" => WalletPaymentStatus.Pending, // waiting for the customer / in process
            null => WalletPaymentStatus.Pending,           // no answer (timeout): ask again with an inquiry
            _ => WalletPaymentStatus.Failed
        };
        return (code, Str(doc, "pp_ResponseMessage"), Str(doc, "pp_RetreivalReferenceNo"), status);
    }

    private async Task<(string?, string?, string?, WalletPaymentStatus)> JazzCashInquireAsync(ResolvedConnection c, WalletPayment p, CancellationToken ct)
    {
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["pp_TxnRefNo"] = p.TxnRef,
            ["pp_MerchantID"] = c.Require("MerchantId"),
            ["pp_Password"] = c.RequireSecret("Password")
        };
        fields["pp_SecureHash"] = JazzCashHash(fields, c.RequireSecret("IntegritySalt"));
        var doc = await PostJsonAsync(c, "JazzCash", "inquiry", $"{Base(c)}/ApplicationAPI/API/PaymentInquiry/Inquire", fields, null, p, ct);
        var code = Str(doc, "pp_ResponseCode");
        var paymentCode = Str(doc, "pp_PaymentResponseCode");
        var status = code != "000" ? WalletPaymentStatus.Pending
            : paymentCode is "121" || Str(doc, "pp_Status") is "Completed" ? WalletPaymentStatus.Succeeded
            : paymentCode is "157" or "124" ? WalletPaymentStatus.Pending
            : WalletPaymentStatus.Failed;
        return (paymentCode ?? code, Str(doc, "pp_PaymentResponseMessage") ?? Str(doc, "pp_ResponseMessage"), Str(doc, "pp_RetreivalReferenceNo"), status);
    }

    /// <summary>HMAC-SHA256 with the integrity salt over "salt&amp;v1&amp;v2..." (non-empty values, keys sorted), upper-case hex.</summary>
    public static string JazzCashHash(SortedDictionary<string, string> fields, string salt)
    {
        var data = salt + "&" + string.Join("&", fields.Where(f => f.Key != "pp_SecureHash" && !string.IsNullOrEmpty(f.Value)).Select(f => f.Value));
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(salt), Encoding.UTF8.GetBytes(data)));
    }

    // ------------------------------------------------------------------ Easypaisa (mobile account)
    private async Task<(string?, string?, string?, WalletPaymentStatus)> EasypaisaChargeAsync(ResolvedConnection c, WalletPayment p, CancellationToken ct)
    {
        var body = new Dictionary<string, string>
        {
            ["orderId"] = p.TxnRef,
            ["storeId"] = c.Require("StoreId"),
            ["transactionAmount"] = p.Amount.ToString("0.00", CultureInfo.InvariantCulture),
            ["transactionType"] = "MA",
            ["mobileAccountNo"] = p.MobileNumber,
            ["emailAddress"] = c.Get("Email") ?? "pos@example.com"
        };
        var doc = await PostJsonAsync(c, "Easypaisa", "ma-charge", $"{Base(c)}/easypay-service/rest/v4/initiate-ma-transaction", body, EasypaisaCredentials(c), p, ct);
        var code = Str(doc, "responseCode");
        var status = code switch { "0000" => WalletPaymentStatus.Succeeded, null => WalletPaymentStatus.Pending, _ => WalletPaymentStatus.Failed };
        return (code, Str(doc, "responseDesc"), Str(doc, "transactionId"), status);
    }

    private async Task<(string?, string?, string?, WalletPaymentStatus)> EasypaisaInquireAsync(ResolvedConnection c, WalletPayment p, CancellationToken ct)
    {
        var body = new Dictionary<string, string> { ["orderId"] = p.TxnRef, ["storeId"] = c.Require("StoreId"), ["accountNum"] = c.Require("UserName") };
        var doc = await PostJsonAsync(c, "Easypaisa", "inquiry", $"{Base(c)}/easypay-service/rest/v4/inquire-transaction", body, EasypaisaCredentials(c), p, ct);
        var txStatus = Str(doc, "transactionStatus");
        var status = txStatus switch
        {
            "PAID" => WalletPaymentStatus.Succeeded,
            "FAILED" or "REVERSED" or "EXPIRED" => WalletPaymentStatus.Failed,
            _ => WalletPaymentStatus.Pending
        };
        return (txStatus ?? Str(doc, "responseCode"), Str(doc, "responseDesc"), Str(doc, "transactionId"), status);
    }

    private static string EasypaisaCredentials(ResolvedConnection c)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c.Require("UserName")}:{c.RequireSecret("Password")}"));

    // ------------------------------------------------------------------ helpers
    private static string Base(ResolvedConnection c) => (c.IsSandbox ? c.Require("SandboxUrl") : c.Require("ProductionUrl")).TrimEnd('/');

    private async Task<JsonDocument?> PostJsonAsync(ResolvedConnection c, string provider, string op, string url, IDictionary<string, string> body,
        string? credentialsHeader, WalletPayment p, CancellationToken ct)
    {
        // Wallet calls wait while the customer approves on the phone, so they get their own longer timeout.
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        if (credentialsHeader is not null) req.Headers.TryAddWithoutValidation("Credentials", credentialsHeader);
        var started = DateTime.UtcNow;
        string raw = "";
        int? statusCode = null;
        string? error = null;
        try
        {
            using var res = await httpFactory.CreateClient("wallets").SendAsync(req, ct);
            statusCode = (int)res.StatusCode;
            raw = await res.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            error = ex is TaskCanceledException ? "Timed out waiting for the customer or the provider." : ex.Message;
        }
        db.IntegrationLogs.Add(new IntegrationLog
        {
            Id = Guid.NewGuid(), Provider = provider, Operation = op, RecordId = p.Id, RecordNumber = p.TxnRef, Success = error is null && statusCode is >= 200 and < 300,
            StatusCode = statusCode, DurationMs = (int)(DateTime.UtcNow - started).TotalMilliseconds,
            Request = $"{op} {p.Amount} from {p.MobileNumber[..4]}*****{p.MobileNumber[^2..]}", // no secrets, masked number
            Response = IntegrationHttp.Cut(raw, 2000), Error = error
        });
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonDocument.Parse(raw); }
        catch (JsonException) { return null; }
    }

    private static string? Str(JsonDocument? doc, string name)
        => doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()
            : null;

    private static string? LocalMobile(string input)
    {
        var intl = PhoneNumbers.ToInternational(input);
        return intl is { Length: 12 } && intl.StartsWith("923") ? "0" + intl[2..] : null;
    }

    private static WalletPaymentDto ToDto(WalletPayment p) => new(p.Id, p.Provider, p.Amount, p.MobileNumber, p.TxnRef, p.Status, p.ProviderCode, p.ProviderMessage,
        p.ProviderTxnId, p.CreatedAt, p.CompletedAt);
}
