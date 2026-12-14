using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Reporting;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Integrations;

/// <summary>format: quickbooks | xero | xlsx. Accounts: override any default account name/code (see AccountingExportService.DefaultAccounts).</summary>
public sealed record AccountingExportRequest(
    [Required] DateOnly From,
    [Required] DateOnly To,
    Guid? StoreId,
    [Required] string Format,
    Dictionary<string, string>? Accounts,
    bool IncludePurchases = true,
    bool IncludeCostOfSales = true);

public sealed record JournalLine(string JournalNo, DateOnly Date, string Account, decimal Debit, decimal Credit, string Description, string? Name);

/// <summary>
/// Daily summary journals for accounting software (9.3): sales by payment method, sales tax, cost of sales, returns,
/// customer receipts, purchases and supplier payments. One balanced journal per day and store.
/// </summary>
public sealed class AccountingExportService(AppDbContext db, IStoreAccess storeAccess, ReportEngine engine)
{
    public static readonly IReadOnlyDictionary<string, string> DefaultAccounts = new Dictionary<string, string>
    {
        ["Cash"] = "Cash on Hand",
        ["Card"] = "Card Clearing",
        ["MobileWallet"] = "Mobile Wallet Clearing",
        ["BankTransfer"] = "Bank",
        ["GiftCard"] = "Gift Card Liability",
        ["StoreCredit"] = "Customer Store Credit",
        ["Loyalty"] = "Loyalty Redemptions",
        ["OnCredit"] = "Accounts Receivable",
        ["Sales"] = "Sales",
        ["SalesReturns"] = "Sales Returns",
        ["SalesTax"] = "Sales Tax Payable",
        ["InputTax"] = "Input Sales Tax",
        ["Rounding"] = "Rounding Differences",
        ["CostOfSales"] = "Cost of Goods Sold",
        ["Inventory"] = "Inventory",
        ["AccountsPayable"] = "Accounts Payable",
        ["SupplierPayments"] = "Bank"
    };

    public async Task<(byte[] Content, string ContentType, string FileName)> ExportAsync(AccountingExportRequest r, CancellationToken ct)
    {
        var lines = await JournalsAsync(r, ct);
        var name = $"journals-{r.From:yyyyMMdd}-{r.To:yyyyMMdd}";
        return r.Format switch
        {
            "quickbooks" => (Csv(["JournalNo", "JournalDate", "AccountName", "Debits", "Credits", "Description", "Name"],
                lines.Select(l => new[] { l.JournalNo, l.Date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture), l.Account, Num(l.Debit), Num(l.Credit), l.Description, l.Name ?? "" })),
                "text/csv", name + "-quickbooks.csv"),
            // Xero manual journals: positive = debit, negative = credit; AccountCode must be your Xero account codes (set them in Accounts).
            "xero" => (Csv(["*Narration", "*Date", "Description", "*AccountCode", "*TaxRate", "*Amount"],
                lines.Select(l => new[] { l.JournalNo, l.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), l.Description, l.Account, "Tax Exempt",
                    (l.Debit - l.Credit).ToString("0.00", CultureInfo.InvariantCulture) })),
                "text/csv", name + "-xero.csv"),
            "xlsx" => (Xlsx(lines), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx"),
            _ => throw new BadRequestException("Format must be quickbooks, xero or xlsx.")
        };
    }

    public async Task<IReadOnlyList<JournalLine>> JournalsAsync(AccountingExportRequest r, CancellationToken ct)
    {
        if (r.To < r.From) throw new BadRequestException("The end date is before the start date.");
        if (r.To.DayNumber - r.From.DayNumber > 366) throw new BadRequestException("Export at most one year at a time.");
        if (r.StoreId is Guid sid) await storeAccess.EnsureCanAccessAsync(sid, ct);
        IReadOnlyList<Guid>? allowed = r.StoreId is Guid only ? [only] : await storeAccess.GetAllowedStoreIdsAsync(ct);
        var acc = new Dictionary<string, string>(DefaultAccounts);
        foreach (var (k, v) in r.Accounts ?? new Dictionary<string, string>()) if (acc.ContainsKey(k) && !string.IsNullOrWhiteSpace(v)) acc[k] = v.Trim();

        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var fromUtc = r.From.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
        var toUtc = r.To.AddDays(1).ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
        DateOnly Local(DateTime utc) => DateOnly.FromDateTime(utc.AddMinutes(offset));
        var stores = await db.Stores.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, ct);

        var journals = new Dictionary<(DateOnly, Guid), List<JournalLine>>();
        void Add(DateOnly day, Guid store, string account, decimal amount, string description, string? name = null)
        {
            if (amount == 0) return;
            var no = $"POS-{stores.GetValueOrDefault(store, "?")}-{day:yyyyMMdd}";
            if (!journals.TryGetValue((day, store), out var list)) journals[(day, store)] = list = [];
            list.Add(new JournalLine(no, day, account, amount > 0 ? Math.Round(amount, 2) : 0, amount < 0 ? Math.Round(-amount, 2) : 0, description, name));
        }

        // ---- sales
        SaleStatus[] sold = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];
        var sq = db.Sales.AsNoTracking().Where(s => sold.Contains(s.Status) && s.CompletedAt >= fromUtc && s.CompletedAt < toUtc);
        if (allowed is not null) sq = sq.Where(s => allowed.Contains(s.StoreId));
        var sales = await sq.Select(s => new { s.StoreId, s.CompletedAt, s.Total, s.TaxTotal, s.Rounding, s.CostTotal }).ToListAsync(ct);
        var payments = await sq.SelectMany(s => s.Payments.Select(p => new { s.StoreId, s.CompletedAt, p.Method, p.Amount })).ToListAsync(ct);

        foreach (var g in payments.GroupBy(p => (Local(p.CompletedAt!.Value), p.StoreId, p.Method)))
            Add(g.Key.Item1, g.Key.StoreId, acc[g.Key.Method.ToString()], g.Sum(p => p.Amount), $"POS sales — {g.Key.Method}");
        foreach (var g in sales.GroupBy(s => (Local(s.CompletedAt!.Value), s.StoreId)))
        {
            var total = g.Sum(s => s.Total);
            var tax = g.Sum(s => s.TaxTotal);
            var rounding = g.Sum(s => s.Rounding);
            Add(g.Key.Item1, g.Key.StoreId, acc["Sales"], -(total - tax - rounding), "POS sales (excluding tax)");
            Add(g.Key.Item1, g.Key.StoreId, acc["SalesTax"], -tax, "Sales tax on POS sales");
            Add(g.Key.Item1, g.Key.StoreId, acc["Rounding"], -rounding, "Cash rounding");
            if (r.IncludeCostOfSales)
            {
                var cost = g.Sum(s => s.CostTotal);
                Add(g.Key.Item1, g.Key.StoreId, acc["CostOfSales"], cost, "Cost of goods sold");
                Add(g.Key.Item1, g.Key.StoreId, acc["Inventory"], -cost, "Cost of goods sold");
            }
        }

        // ---- returns
        var rq = db.SaleReturns.AsNoTracking().Where(x => !x.IsVoid && x.Date >= fromUtc && x.Date < toUtc);
        if (allowed is not null) rq = rq.Where(x => allowed.Contains(x.StoreId));
        var returns = await rq.Select(x => new { x.StoreId, x.Date, x.RefundTotal, x.TaxTotal, x.RefundPaymentMethod,
            Cost = x.Lines.Where(l => l.Disposition == ReturnDisposition.Sellable).Sum(l => l.Quantity * l.UnitCost) }).ToListAsync(ct);
        foreach (var g in returns.GroupBy(x => (Local(x.Date), x.StoreId, x.RefundPaymentMethod)))
        {
            var (day, store, method) = g.Key;
            Add(day, store, acc["SalesReturns"], g.Sum(x => x.RefundTotal - x.TaxTotal), "Customer returns (excluding tax)");
            Add(day, store, acc["SalesTax"], g.Sum(x => x.TaxTotal), "Sales tax on returns");
            Add(day, store, acc[method.ToString()], -g.Sum(x => x.RefundTotal), $"Refunds — {method}");
            if (r.IncludeCostOfSales)
            {
                Add(day, store, acc["Inventory"], g.Sum(x => x.Cost), "Returned stock");
                Add(day, store, acc["CostOfSales"], -g.Sum(x => x.Cost), "Returned stock");
            }
        }

        // ---- customer receipts (udhaar paid back) — not tied to a store, booked on the first store
        var firstStore = r.StoreId ?? allowed?.FirstOrDefault() ?? stores.Keys.FirstOrDefault();
        if (r.StoreId is null || r.StoreId == firstStore)
        {
            var receipts = await db.CustomerLedger.AsNoTracking().Where(l => l.Type == LedgerEntryType.PaymentReceived && l.Date >= fromUtc && l.Date < toUtc)
                .Select(l => new { l.Date, l.Credit, l.PaymentMethod }).ToListAsync(ct);
            foreach (var g in receipts.GroupBy(x => (Local(x.Date), x.PaymentMethod ?? PaymentMethod.Cash)))
            {
                Add(g.Key.Item1, firstStore, acc[g.Key.Item2.ToString()], g.Sum(x => x.Credit), "Customer payments received");
                Add(g.Key.Item1, firstStore, acc["OnCredit"], -g.Sum(x => x.Credit), "Customer payments received");
            }
        }

        // ---- purchases and supplier payments
        if (r.IncludePurchases)
        {
            var gq = db.GoodsReceipts.AsNoTracking().Where(g => g.ReceivedAt >= fromUtc && g.ReceivedAt < toUtc);
            if (allowed is not null) gq = gq.Where(g => allowed.Contains(g.StoreId));
            foreach (var g in (await gq.Select(g => new { g.StoreId, g.ReceivedAt, g.Subtotal, g.TaxTotal, g.Total }).ToListAsync(ct)).GroupBy(g => (Local(g.ReceivedAt), g.StoreId)))
            {
                Add(g.Key.Item1, g.Key.StoreId, acc["Inventory"], g.Sum(x => x.Subtotal), "Goods received");
                Add(g.Key.Item1, g.Key.StoreId, acc["InputTax"], g.Sum(x => x.TaxTotal), "Input tax on purchases");
                Add(g.Key.Item1, g.Key.StoreId, acc["AccountsPayable"], -g.Sum(x => x.Total), "Goods received");
                Add(g.Key.Item1, g.Key.StoreId, acc["Rounding"], -(g.Sum(x => x.Subtotal + x.TaxTotal) - g.Sum(x => x.Total)), "Purchase rounding");
            }
            if (r.StoreId is null || r.StoreId == firstStore)
            {
                var paid = await db.SupplierLedger.AsNoTracking().Where(l => l.Type == SupplierLedgerType.Payment && l.Date >= fromUtc && l.Date < toUtc)
                    .Select(l => new { l.Date, l.Debit }).ToListAsync(ct);
                foreach (var g in paid.GroupBy(x => Local(x.Date)))
                {
                    Add(g.Key, firstStore, acc["AccountsPayable"], g.Sum(x => x.Debit), "Supplier payments");
                    Add(g.Key, firstStore, acc["SupplierPayments"], -g.Sum(x => x.Debit), "Supplier payments");
                }
            }
        }

        // Every journal must balance; tiny cent differences from rounding go to the rounding account.
        var result = new List<JournalLine>();
        foreach (var ((day, store), list) in journals.OrderBy(j => j.Key.Item1).ThenBy(j => stores.GetValueOrDefault(j.Key.Item2)))
        {
            var merged = list.GroupBy(l => (l.Account, l.Description)).Select(g =>
            {
                var net = g.Sum(x => x.Debit - x.Credit);
                return g.First() with { Debit = net > 0 ? net : 0, Credit = net < 0 ? -net : 0 };
            }).Where(l => l.Debit != 0 || l.Credit != 0).ToList();
            var diff = merged.Sum(l => l.Debit - l.Credit);
            if (diff != 0)
            {
                if (Math.Abs(diff) > 1) throw new InvalidOperationException($"Journal {merged[0].JournalNo} is out of balance by {diff}.");
                merged.Add(new JournalLine(merged[0].JournalNo, day, acc["Rounding"], diff < 0 ? -diff : 0, diff > 0 ? diff : 0, "Rounding", null));
            }
            result.AddRange(merged);
        }
        return result;
    }

    private static string Num(decimal v) => v == 0 ? "" : v.ToString("0.00", CultureInfo.InvariantCulture);

    private static byte[] Csv(string[] header, IEnumerable<string[]> rows)
    {
        static string Q(string s)
        {
            // Guard against spreadsheet formula injection, but keep negative numbers as numbers.
            if (s.Length > 0 && "=+-@".Contains(s[0]) && !decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out _)) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', header.Select(Q)));
        foreach (var r in rows) sb.AppendLine(string.Join(',', r.Select(Q)));
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    private static byte[] Xlsx(IReadOnlyList<JournalLine> lines)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Journals");
        string[] header = ["Journal", "Date", "Account", "Debit", "Credit", "Description"];
        for (var i = 0; i < header.Length; i++) { ws.Cell(1, i + 1).Value = header[i]; ws.Cell(1, i + 1).Style.Font.Bold = true; }
        var row = 2;
        foreach (var l in lines)
        {
            ws.Cell(row, 1).Value = l.JournalNo;
            ws.Cell(row, 2).Value = l.Date.ToDateTime(TimeOnly.MinValue);
            ws.Cell(row, 2).Style.DateFormat.Format = "yyyy-mm-dd";
            ws.Cell(row, 3).Value = l.Account;
            if (l.Debit != 0) ws.Cell(row, 4).Value = (double)l.Debit;
            if (l.Credit != 0) ws.Cell(row, 5).Value = (double)l.Credit;
            ws.Cell(row, 6).Value = l.Description;
            row++;
        }
        ws.Range(2, 4, Math.Max(2, row), 5).Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
