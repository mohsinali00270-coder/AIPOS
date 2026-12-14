using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.CustomFields;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Pos;

/// <summary>Receipt data and renderings for thermal printers (58/80 mm text) and A4/HTML (RCP-01..04).</summary>
public sealed class ReceiptService(AppDbContext db, ICustomFieldService fields)
{
    /// <summary>Builds the receipt. The first print is the original; every later print is marked DUPLICATE (RCP-03).</summary>
    public async Task<ReceiptDto> BuildAsync(Guid saleId, bool countPrint, CancellationToken ct)
    {
        var s = await db.Sales.Include(x => x.Customer).Include(x => x.Lines).Include(x => x.Payments).AsSplitQuery()
                    .FirstOrDefaultAsync(x => x.Id == saleId, ct) ?? throw new NotFoundException("Sale", saleId);
        if (s.Status == SaleStatus.Held) throw new BadRequestException("Held sales have no receipt yet.");

        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == s.TenantId, ct);
        var store = await db.Stores.AsNoTracking().FirstAsync(x => x.Id == s.StoreId, ct);
        var registerName = await db.Registers.Where(r => r.Id == s.RegisterId).Select(r => r.Name).FirstAsync(ct);

        var isDuplicate = s.PrintCount > 0;
        if (countPrint)
        {
            await db.Sales.Where(x => x.Id == s.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.PrintCount, x => x.PrintCount + 1), ct);
        }

        // Custom fields flagged "show on receipt" (sale, line, product, variant)
        var saleFields = await ReceiptFieldsAsync(CustomFieldEntity.Sale, ct);
        var lineFields = await ReceiptFieldsAsync(CustomFieldEntity.SaleLine, ct);
        var productFields = await ReceiptFieldsAsync(CustomFieldEntity.Product, ct);
        var variantFields = await ReceiptFieldsAsync(CustomFieldEntity.ProductVariant, ct);

        var variantIds = s.Lines.Select(l => l.VariantId).Distinct().ToList();
        var catalog = productFields.Count + variantFields.Count == 0
            ? new Dictionary<Guid, (string? P, string? V)>()
            : await db.ProductVariants.IgnoreQueryFilters().AsNoTracking().Where(v => variantIds.Contains(v.Id))
                .Select(v => new { v.Id, P = v.Product.CustomFields, V = v.CustomFields })
                .ToDictionaryAsync(v => v.Id, v => (v.P, v.V), ct);

        var lines = s.Lines.OrderBy(l => l.LineNo).Select(l =>
        {
            var extras = new List<string>();
            if (catalog.TryGetValue(l.VariantId, out var cf))
            {
                extras.AddRange(Render(productFields, cf.P));
                extras.AddRange(Render(variantFields, cf.V));
            }
            extras.AddRange(Render(lineFields, l.CustomFields));
            if (!string.IsNullOrWhiteSpace(l.Note)) extras.Add(l.Note);
            if (l.PromotionDiscount > 0) extras.Add($"Promo -{l.PromotionDiscount:N2}");
            return new ReceiptLineDto(l.Name, l.Sku, l.Quantity, l.UnitPrice, l.DiscountAmount + l.PromotionDiscount, l.NetTotal, extras);
        }).ToList();

        var extra = Render(saleFields, s.CustomFields).Select(x => { var i = x.IndexOf(':'); return new KeyValuePair<string, string>(x[..i], x[(i + 2)..]); }).ToList();

        var number = s.Number ?? s.ClientNumber ?? s.Id.ToString("N")[..8];
        // Simple verifiable QR payload; replace with the tax authority format when the FBR plug-in is added (RCP-04).
        var qr = $"AIPOS|{tenant.Code}|{number}|{s.CompletedAt:yyyyMMddHHmmss}|{s.Total.ToString("0.00", CultureInfo.InvariantCulture)}";
        // Phase 7: FBR fiscal invoice number and QR (RCP-04) once the sale has been reported.
        var fbrNumber = await db.FiscalInvoices.AsNoTracking().Where(f => f.SaleId == s.Id && f.Status == FiscalStatus.Posted)
            .Select(f => f.FbrInvoiceNumber).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrEmpty(fbrNumber))
        {
            extra.Insert(0, new KeyValuePair<string, string>("FBR Invoice #", fbrNumber));
            qr = fbrNumber;
        }

        return new ReceiptDto(
            tenant.Name, store.Name, store.Address, store.Phone, store.TaxNumber, tenant.ReceiptHeader, tenant.ReceiptFooter, tenant.CurrencyCode,
            number, ToLocal(s.CompletedAt ?? s.CreatedAt, tenant.TimeZone), s.CashierName, registerName,
            s.Customer?.Name, s.Customer?.Phone, isDuplicate, lines,
            s.Subtotal, s.LineDiscountTotal + s.BillDiscount, s.TaxTotal, tenant.PricesIncludeTax, s.Rounding, s.Total,
            s.Payments.Select(p => new SalePaymentDto(p.Method, p.Amount, p.Tendered, p.Change, p.Reference)).ToList(), s.ChangeDue,
            s.LoyaltyEarned, s.Customer?.LoyaltyPoints, s.Customer is { Balance: > 0 } ? s.Customer.Balance : null,
            extra, qr);
    }

    /// <summary>Plain text for ESC/POS thermal printers. 48 columns = 80 mm, 32 columns = 58 mm.</summary>
    public static string RenderText(ReceiptDto r, int width = 48)
    {
        width = Math.Clamp(width, 32, 64);
        var sb = new StringBuilder();
        void Center(string? text) { if (!string.IsNullOrWhiteSpace(text)) foreach (var line in Wrap(text, width)) sb.AppendLine(line.PadLeft((width + line.Length) / 2)); }
        void Rule() => sb.AppendLine(new string('-', width));
        void Pair(string left, string right) => sb.AppendLine(left.Length + right.Length + 1 > width
            ? left + Environment.NewLine + right.PadLeft(width)
            : left + right.PadLeft(width - left.Length));
        string M(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);

        Center(r.BusinessName);
        if (r.StoreName != r.BusinessName) Center(r.StoreName);
        Center(r.StoreAddress);
        Center(r.StorePhone);
        if (!string.IsNullOrWhiteSpace(r.TaxNumber)) Center($"NTN/STRN: {r.TaxNumber}");
        Center(r.Header);
        if (r.IsDuplicate) Center("*** DUPLICATE ***");
        Rule();
        Pair($"Receipt: {r.Number}", r.Date.ToString("dd-MMM-yy HH:mm", CultureInfo.InvariantCulture));
        Pair($"Cashier: {r.CashierName}", r.RegisterName);
        if (r.CustomerName is not null) Pair($"Customer: {r.CustomerName}", r.CustomerPhone ?? "");
        foreach (var (k, v) in r.ExtraFields) Pair($"{k}:", v);
        Rule();

        foreach (var l in r.Lines)
        {
            foreach (var line in Wrap(l.Name, width)) sb.AppendLine(line);
            Pair($"  {l.Quantity.ToString("0.###", CultureInfo.InvariantCulture)} x {M(l.UnitPrice)}", M(l.NetTotal));
            if (l.Discount > 0) Pair("  Discount", "-" + M(l.Discount));
            foreach (var e in l.Extras) foreach (var line in Wrap("  " + e, width)) sb.AppendLine(line);
        }

        Rule();
        Pair("Subtotal", M(r.Subtotal));
        if (r.Discounts > 0) Pair("Discounts", "-" + M(r.Discounts));
        Pair(r.PricesIncludeTax ? "Tax (included)" : "Tax", M(r.Tax));
        if (r.Rounding != 0) Pair("Rounding", M(r.Rounding));
        Pair($"TOTAL {r.Currency}", M(r.Total));
        Rule();
        foreach (var p in r.Payments)
        {
            Pair(PaymentLabel(p.Method) + (p.Reference is null ? "" : $" ({p.Reference})"), M(p.Method == PaymentMethod.Cash ? p.Tendered : p.Amount));
        }
        if (r.ChangeDue > 0) Pair("Change", M(r.ChangeDue));
        if (r.LoyaltyEarned > 0) Pair("Points earned", r.LoyaltyEarned.ToString("0", CultureInfo.InvariantCulture));
        if (r.LoyaltyBalance is decimal lb) Pair("Points balance", lb.ToString("0", CultureInfo.InvariantCulture));
        if (r.CustomerBalance is decimal cb) Pair("Account balance", M(cb));
        Rule();
        Center(r.Footer);
        Center(r.QrText);
        return sb.ToString();
    }

    /// <summary>Minimal print-ready HTML (A4 or thermal) with the QR payload as text for the client to render.</summary>
    public static string RenderHtml(ReceiptDto r)
    {
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string M(decimal v) => v.ToString("N2", CultureInfo.InvariantCulture);
        var rows = new StringBuilder();
        foreach (var l in r.Lines)
        {
            rows.Append($"<tr><td>{E(l.Name)}<div class='x'>{E(l.Sku)}{string.Concat(l.Extras.Select(x => " · " + E(x)))}</div></td>")
                .Append($"<td class='n'>{l.Quantity.ToString("0.###", CultureInfo.InvariantCulture)}</td><td class='n'>{M(l.UnitPrice)}</td>")
                .Append($"<td class='n'>{(l.Discount > 0 ? "-" + M(l.Discount) : "")}</td><td class='n'>{M(l.NetTotal)}</td></tr>");
        }
        var pays = string.Concat(r.Payments.Select(p => $"<tr><td>{E(PaymentLabel(p.Method))} {E(p.Reference)}</td><td class='n'>{M(p.Method == PaymentMethod.Cash ? p.Tendered : p.Amount)}</td></tr>"));

        return $$"""
<!DOCTYPE html><html><head><meta charset="utf-8"><title>Receipt {{E(r.Number)}}</title>
<style>body{font-family:system-ui,sans-serif;max-width:720px;margin:24px auto;color:#111}h1{font-size:20px;margin:0}
.m{color:#555;font-size:13px}table{width:100%;border-collapse:collapse;margin-top:12px;font-size:14px}td,th{padding:6px 4px;border-bottom:1px solid #eee;text-align:left}
.n{text-align:right}.x{color:#777;font-size:12px}.t td{font-weight:600}.dup{color:#b00;font-weight:700}@media print{body{margin:0} }</style></head><body>
<h1>{{E(r.BusinessName)}}</h1><div class="m">{{E(r.StoreName)}} · {{E(r.StoreAddress)}} · {{E(r.StorePhone)}}</div>
{{(r.IsDuplicate ? "<p class='dup'>DUPLICATE</p>" : "")}}
<p class="m">Receipt <b>{{E(r.Number)}}</b> · {{r.Date:dd MMM yyyy HH:mm}} · Cashier {{E(r.CashierName)}}{{(r.CustomerName is null ? "" : " · Customer " + E(r.CustomerName))}}</p>
<table><tr><th>Item</th><th class="n">Qty</th><th class="n">Price</th><th class="n">Disc.</th><th class="n">Amount</th></tr>{{rows}}</table>
<table><tr><td>Subtotal</td><td class="n">{{M(r.Subtotal)}}</td></tr><tr><td>Discounts</td><td class="n">-{{M(r.Discounts)}}</td></tr>
<tr><td>{{(r.PricesIncludeTax ? "Tax (included)" : "Tax")}}</td><td class="n">{{M(r.Tax)}}</td></tr><tr><td>Rounding</td><td class="n">{{M(r.Rounding)}}</td></tr>
<tr class="t"><td>Total {{E(r.Currency)}}</td><td class="n">{{M(r.Total)}}</td></tr>{{pays}}<tr><td>Change</td><td class="n">{{M(r.ChangeDue)}}</td></tr></table>
<p class="m">{{E(r.Footer)}}</p><p class="x">{{E(r.QrText)}}</p></body></html>
""";
    }

    // ------------------------------------------------------------------ helpers
    private async Task<List<(string Key, string Label)>> ReceiptFieldsAsync(CustomFieldEntity entity, CancellationToken ct)
        => (await fields.GetDefinitionsAsync(entity, ct)).Where(f => f.ShowOnReceipt).Select(f => (f.Key, f.Label)).ToList();

    private static IEnumerable<string> Render(List<(string Key, string Label)> defs, string? json)
    {
        if (defs.Count == 0 || string.IsNullOrWhiteSpace(json)) yield break;
        using var doc = JsonDocument.Parse(json);
        foreach (var (key, label) in defs)
        {
            if (!doc.RootElement.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) continue;
            var text = v.ValueKind switch
            {
                JsonValueKind.Array => string.Join(", ", v.EnumerateArray().Select(x => x.ToString())),
                JsonValueKind.True => "Yes",
                JsonValueKind.False => "No",
                _ => v.ToString()
            };
            yield return $"{label}: {text}";
        }
    }

    private static string PaymentLabel(PaymentMethod m) => m switch
    {
        PaymentMethod.MobileWallet => "Mobile wallet",
        PaymentMethod.BankTransfer => "Bank transfer",
        PaymentMethod.GiftCard => "Gift card",
        PaymentMethod.StoreCredit => "Store credit",
        PaymentMethod.Loyalty => "Points",
        PaymentMethod.OnCredit => "On account",
        _ => m.ToString()
    };

    private static IEnumerable<string> Wrap(string text, int width)
    {
        for (var i = 0; i < text.Length; i += width) yield return text.Substring(i, Math.Min(width, text.Length - i));
    }

    private static DateTime ToLocal(DateTime utc, string zone)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), ShiftService.FindZone(zone));
}
