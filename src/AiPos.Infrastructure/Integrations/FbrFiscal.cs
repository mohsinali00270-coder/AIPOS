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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Integrations;

public sealed record FiscalResultDto(Guid Id, FiscalStatus Status, string Usin, string? FbrInvoiceNumber, string? QrText, string? Error, int Attempts, DateTime? PostedAt);

/// <summary>Talks to FBR: the cloud web API (bearer token) or the FBR fiscal component on the shop network.</summary>
public sealed class FbrClient(IntegrationHttp http)
{
    // Commonly published endpoints for FBR's POS (IMS) integration. They are settings: check FBR's current technical specification.
    public const string DefaultProductionUrl = "https://gw.fbr.gov.pk/imsp/v1/api/Live/PostData";
    public const string DefaultSandboxUrl = "https://esp.fbr.gov.pk:8244/FBR/v1/api/Live/PostData";
    public const string DefaultLocalUrl = "http://localhost:8524/api/IMSFiscal/GetInvoiceNumberByModel";

    public sealed record Response(bool Ok, string? InvoiceNumber, string? Message);

    public async Task<Response> PostAsync(ResolvedConnection c, JsonObject invoice, Guid recordId, string usin, CancellationToken ct)
    {
        var local = c.Get("Mode") == "local";
        var url = local ? c.Require("LocalUrl") : c.IsSandbox ? c.Require("SandboxUrl") : c.Require("ProductionUrl");
        var body = invoice.ToJsonString();
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (!local) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.RequireSecret("Token"));

        // The fiscal component runs on the shop's own network by design, so private addresses are allowed in local mode.
        var r = await http.SendAsync("FBR", "post-invoice", req, recordId, usin, allowPrivateHost: local, ct, body);
        if (string.IsNullOrWhiteSpace(r.Body)) return new Response(false, null, r.Error ?? "Empty response from FBR.");

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            string? Prop(string name)
            {
                if (root.ValueKind != JsonValueKind.Object) return null;
                foreach (var p in root.EnumerateObject())
                    if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        return p.Value.ValueKind switch { JsonValueKind.String => p.Value.GetString(), JsonValueKind.Null => null, _ => p.Value.ToString() };
                return null;
            }
            var code = Prop("Code");
            var number = Prop("InvoiceNumber");
            var message = Prop("Response") ?? Prop("Errors");
            // Code 100 = invoice received. Anything else is an error described in Response/Errors.
            return code == "100" && !string.IsNullOrWhiteSpace(number) && !number.StartsWith("Not Available", StringComparison.OrdinalIgnoreCase)
                ? new Response(true, number, message)
                : new Response(false, null, $"FBR code {code ?? "?"}: {message ?? r.Error ?? "unknown error"}");
        }
        catch (JsonException)
        {
            return new Response(false, null, $"Unreadable FBR response ({r.Error ?? "HTTP " + r.StatusCode}).");
        }
    }
}

/// <summary>
/// FBR POS integration (Tier-1 retailers): every completed sale (and, optionally, every return as a credit note) is
/// posted to FBR; the FBR invoice number and its QR code go on the receipt. Posting happens right after the sale
/// (the register may also ask for it synchronously) and is retried by the outbox until it succeeds.
/// </summary>
public sealed class FiscalService(AppDbContext db, ICurrentUser me, IntegrationStore store, FbrClient fbr, IStoreAccess storeAccess, ILogger<FiscalService> log)
{
    public const int MaxAttempts = 30;

    /// <summary>Posts now if not yet posted. Used by the register right after a sale (to print the number) and by the outbox.</summary>
    public async Task<FiscalResultDto?> PostSaleAsync(Guid saleId, CancellationToken ct)
    {
        var c = await store.GetAsync(IntegrationProvider.Fbr, enabledOnly: true, ct);
        if (c is null) return null;

        var existing = await db.FiscalInvoices.FirstOrDefaultAsync(f => f.SaleId == saleId, ct);
        if (existing is { Status: FiscalStatus.Posted or FiscalStatus.Skipped }) return ToDto(existing);

        var sale = await db.Sales.AsNoTracking().Include(s => s.Lines).Include(s => s.Payments).Include(s => s.Customer)
            .FirstOrDefaultAsync(s => s.Id == saleId, ct) ?? throw new NotFoundException("Sale", saleId);
        if (sale.Status is not (SaleStatus.Completed or SaleStatus.PartiallyReturned or SaleStatus.Returned)) return existing is null ? null : ToDto(existing);
        await storeAccess.EnsureCanAccessAsync(sale.StoreId, ct);

        var storeInfo = await db.Stores.AsNoTracking().Where(s => s.Id == sale.StoreId).Select(s => new { s.Code }).FirstAsync(ct);
        var usin = sale.Number ?? sale.ClientNumber ?? sale.Id.ToString("N")[..12];
        var fi = existing ?? NewInvoice(sale.StoreId, usin, 1, null, sale.Total, saleId: sale.Id);

        var posId = PosIdFor(c, storeInfo.Code);
        if (posId is null)
        {
            fi.Status = FiscalStatus.Skipped;
            fi.LastError = $"No FBR POS ID for store {storeInfo.Code}. Add it in the FBR integration settings.";
            await db.SaveChangesAsync(ct);
            return ToDto(fi);
        }

        var pct = await PctCodesAsync(c, sale.Lines.Select(l => l.ProductId), ct);
        var invoice = Build(posId.Value, usin, sale.CompletedAt ?? sale.CreatedAt, await OffsetAsync(ct), 1, null,
            sale.Customer?.Name, sale.Customer?.Phone, PaymentMode(sale.Payments.Select(p => p.Method).Distinct().ToList()),
            sale.Lines.Select(l => (l.Sku, l.Name, l.Quantity, pct.GetValueOrDefault(l.ProductId, c.Require("DefaultPctCode")), l.TaxRate,
                l.NetTotal - l.TaxAmount, l.TaxAmount, l.DiscountAmount + l.PromotionDiscount + l.BillDiscountShare)).ToList());
        return await SendAsync(c, fi, invoice, ct);
    }

    public async Task<FiscalResultDto?> PostReturnAsync(Guid returnId, CancellationToken ct)
    {
        var c = await store.GetAsync(IntegrationProvider.Fbr, enabledOnly: true, ct);
        if (c is null || !c.Flag("PostReturns", true)) return null;

        var existing = await db.FiscalInvoices.FirstOrDefaultAsync(f => f.ReturnId == returnId, ct);
        if (existing is { Status: FiscalStatus.Posted or FiscalStatus.Skipped }) return ToDto(existing);

        var ret = await db.SaleReturns.AsNoTracking().Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == returnId, ct)
                  ?? throw new NotFoundException("Return", returnId);
        if (ret.IsVoid) return null;
        var storeInfo = await db.Stores.AsNoTracking().Where(s => s.Id == ret.StoreId).Select(s => new { s.Code }).FirstAsync(ct);
        var refUsin = ret.OriginalSaleId is Guid sid
            ? await db.FiscalInvoices.Where(f => f.SaleId == sid && f.Status == FiscalStatus.Posted).Select(f => f.Usin).FirstOrDefaultAsync(ct)
            : null;
        var usin = ret.Number ?? ret.ClientNumber ?? ret.Id.ToString("N")[..12];
        var fi = existing ?? NewInvoice(ret.StoreId, usin, 3, refUsin, ret.RefundTotal, returnId: ret.Id);

        var posId = PosIdFor(c, storeInfo.Code);
        if (posId is null)
        {
            fi.Status = FiscalStatus.Skipped;
            fi.LastError = $"No FBR POS ID for store {storeInfo.Code}.";
            await db.SaveChangesAsync(ct);
            return ToDto(fi);
        }
        var pct = await PctCodesAsync(c, ret.Lines.Select(l => l.ProductId), ct);
        var invoice = Build(posId.Value, usin, ret.Date, await OffsetAsync(ct), 3, refUsin, null, null, 1,
            ret.Lines.Select(l => (l.Sku, l.Name, l.Quantity, pct.GetValueOrDefault(l.ProductId, c.Require("DefaultPctCode")),
                l.LineTotal - l.TaxAmount > 0 && l.TaxAmount > 0 ? Math.Round(l.TaxAmount / (l.LineTotal - l.TaxAmount) * 100, 2) : 0m,
                l.LineTotal - l.TaxAmount, l.TaxAmount, 0m)).ToList());
        return await SendAsync(c, fi, invoice, ct);
    }

    private FiscalInvoice NewInvoice(Guid storeId, string usin, int type, string? refUsin, decimal total, Guid? saleId = null, Guid? returnId = null)
    {
        var fi = new FiscalInvoice
        {
            Id = Guid.NewGuid(), StoreId = storeId, SaleId = saleId, ReturnId = returnId, Usin = usin, InvoiceType = type, RefUsin = refUsin,
            TotalBillAmount = total, Status = FiscalStatus.Pending
        };
        db.FiscalInvoices.Add(fi);
        return fi;
    }

    private async Task<FiscalResultDto> SendAsync(ResolvedConnection c, FiscalInvoice fi, JsonObject invoice, CancellationToken ct)
    {
        fi.Attempts++;
        fi.RequestJson = invoice.ToJsonString();
        var r = await fbr.PostAsync(c, invoice, fi.SaleId ?? fi.ReturnId ?? fi.Id, fi.Usin, ct);
        if (r.Ok)
        {
            fi.Status = FiscalStatus.Posted;
            fi.FbrInvoiceNumber = r.InvoiceNumber;
            fi.PostedAt = DateTime.UtcNow;
            fi.LastError = null;
        }
        else
        {
            fi.Status = FiscalStatus.Failed;
            fi.LastError = IntegrationHttp.Cut(r.Message, 1000);
            log.LogWarning("FBR post failed for {Usin}: {Error}", fi.Usin, r.Message);
        }
        await db.SaveChangesAsync(ct);
        await store.MarkAsync(IntegrationProvider.Fbr, r.Ok, r.Ok ? null : r.Message, ct);
        return ToDto(fi);
    }

    /// <summary>FBR IMS invoice model. Values are tax-exclusive per line with tax shown separately.</summary>
    private static JsonObject Build(long posId, string usin, DateTime atUtc, int offsetMinutes, int invoiceType, string? refUsin,
        string? buyerName, string? buyerPhone, int paymentMode,
        List<(string Sku, string Name, decimal Qty, string Pct, decimal TaxRate, decimal SaleValue, decimal Tax, decimal Discount)> lines)
    {
        static decimal R(decimal v) => Math.Round(v, 2);
        var items = new JsonArray();
        foreach (var l in lines)
            items.Add(new JsonObject
            {
                ["ItemCode"] = l.Sku, ["ItemName"] = l.Name.Length > 100 ? l.Name[..100] : l.Name, ["Quantity"] = l.Qty, ["PCTCode"] = l.Pct,
                ["TaxRate"] = R(l.TaxRate), ["SaleValue"] = R(l.SaleValue), ["TotalAmount"] = R(l.SaleValue + l.Tax), ["TaxCharged"] = R(l.Tax),
                ["Discount"] = R(l.Discount), ["FurtherTax"] = 0m, ["InvoiceType"] = invoiceType, ["RefUSIN"] = refUsin
            });
        var saleValue = lines.Sum(l => l.SaleValue);
        var tax = lines.Sum(l => l.Tax);
        return new JsonObject
        {
            ["InvoiceNumber"] = "",
            ["POSID"] = posId,
            ["USIN"] = usin,
            ["DateTime"] = atUtc.AddMinutes(offsetMinutes).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["BuyerNTN"] = null,
            ["BuyerCNIC"] = null,
            ["BuyerName"] = buyerName,
            ["BuyerPhoneNumber"] = buyerPhone,
            ["TotalBillAmount"] = R(saleValue + tax),
            ["TotalQuantity"] = lines.Sum(l => l.Qty),
            ["TotalSaleValue"] = R(saleValue),
            ["TotalTaxCharged"] = R(tax),
            ["Discount"] = R(lines.Sum(l => l.Discount)),
            ["FurtherTax"] = 0m,
            ["PaymentMode"] = paymentMode,
            ["RefUSIN"] = refUsin,
            ["InvoiceType"] = invoiceType,
            ["Items"] = items
        };
    }

    /// <summary>FBR payment modes: 1 cash, 2 card, 3 gift voucher, 4 loyalty card, 5 mixed, 6 cheque.</summary>
    private static int PaymentMode(List<PaymentMethod> methods) => methods.Count != 1 ? 5 : methods[0] switch
    {
        PaymentMethod.Cash => 1,
        PaymentMethod.Card or PaymentMethod.MobileWallet or PaymentMethod.BankTransfer => 2,
        PaymentMethod.GiftCard => 3,
        PaymentMethod.Loyalty => 4,
        _ => 1
    };

    private static long? PosIdFor(ResolvedConnection c, string storeCode)
    {
        foreach (var part in (c.Get("PosIds") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv.Length == 2 && kv[0].Equals(storeCode, StringComparison.OrdinalIgnoreCase) && long.TryParse(kv[1], out var id)) return id;
        }
        return null;
    }

    /// <summary>PCT codes come from a product custom field (default key "pct_code"), so no schema change is needed.</summary>
    private async Task<Dictionary<Guid, string>> PctCodesAsync(ResolvedConnection c, IEnumerable<Guid> productIds, CancellationToken ct)
    {
        var field = c.Get("PctCodeField") ?? "pct_code";
        var ids = productIds.Distinct().ToList();
        var rows = await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.CustomFields }).ToListAsync(ct);
        var result = new Dictionary<Guid, string>();
        foreach (var r in rows)
        {
            if (string.IsNullOrWhiteSpace(r.CustomFields)) continue;
            try
            {
                using var doc = JsonDocument.Parse(r.CustomFields);
                if (doc.RootElement.TryGetProperty(field, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number && v.ToString() is { Length: > 0 } code)
                    result[r.Id] = code;
            }
            catch (JsonException) { /* ignore bad JSON */ }
        }
        return result;
    }

    private async Task<int> OffsetAsync(CancellationToken ct)
    {
        var zone = await db.Tenants.AsNoTracking().Where(t => t.Id == me.TenantId).Select(t => t.TimeZone).FirstOrDefaultAsync(ct) ?? "Asia/Karachi";
        return (int)Pos.ShiftService.FindZone(zone).GetUtcOffset(DateTime.UtcNow).TotalMinutes;
    }

    // ------------------------------------------------------------------ queries
    public async Task<FiscalResultDto?> ForSaleAsync(Guid saleId, CancellationToken ct)
        => await db.FiscalInvoices.AsNoTracking().Where(f => f.SaleId == saleId).Select(f => ToDto(f)).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<FiscalResultDto>> ProblemsAsync(int take, CancellationToken ct)
        => await db.FiscalInvoices.AsNoTracking().Where(f => f.Status == FiscalStatus.Failed || f.Status == FiscalStatus.Pending || f.Status == FiscalStatus.Skipped)
            .OrderByDescending(f => f.CreatedAt).Take(Math.Clamp(take, 1, 500)).Select(f => ToDto(f)).ToListAsync(ct);

    public async Task<int> RetryFailedAsync(CancellationToken ct)
    {
        var failed = await db.FiscalInvoices.AsNoTracking().Where(f => f.Status == FiscalStatus.Failed || f.Status == FiscalStatus.Pending)
            .Select(f => new { f.SaleId, f.ReturnId }).Take(500).ToListAsync(ct);
        var n = 0;
        foreach (var f in failed)
        {
            var r = f.SaleId is Guid s ? await PostSaleAsync(s, ct) : f.ReturnId is Guid rid ? await PostReturnAsync(rid, ct) : null;
            if (r?.Status == FiscalStatus.Posted) n++;
        }
        return n;
    }

    /// <summary>FBR asks for a QR code that encodes the FBR invoice number.</summary>
    public static FiscalResultDto ToDto(FiscalInvoice f)
        => new(f.Id, f.Status, f.Usin, f.FbrInvoiceNumber, f.FbrInvoiceNumber, f.LastError, f.Attempts, f.PostedAt);
}
