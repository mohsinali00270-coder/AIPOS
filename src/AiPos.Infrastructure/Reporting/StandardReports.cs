using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Reporting;

public sealed record StandardReport(string Key, string Name, string Category, string Description, QuerySpec? Spec);

/// <summary>Built-in reports (7.1). Most are fixed specs on the semantic engine; a few need custom logic.</summary>
public sealed class StandardReports(AppDbContext db, ReportEngine engine, IPermissionService permissions, ICurrentUser me, IStoreAccess storeAccess)
{
    private static QuerySpec S(string dataset, string[] measures, string[]? dims = null, int limit = 400, List<SortSpec>? sort = null)
        => new(dataset, measures.ToList(), dims?.ToList(), null, null, null, null, sort, limit, null);

    public static readonly IReadOnlyList<StandardReport> All =
    [
        new("sales-by-day", "Sales by day", "Sales", "Net sales, bills, average bill and discounts per day.", S("sales", ["netSales", "transactions", "averageBasket", "discounts"], ["date"])),
        new("sales-by-hour", "Sales by hour", "Sales", "Busy hours: sales and bills per hour of day.", S("sales", ["netSales", "transactions"], ["hour"])),
        new("sales-by-weekday", "Sales by day of week", "Sales", "Which days are strongest.", S("sales", ["netSales", "transactions", "averageBasket"], ["weekday"])),
        new("sales-by-store", "Sales by store", "Sales", "Compare branches.", S("sales", ["netSales", "transactions", "averageBasket"], ["store"])),
        new("sales-by-cashier", "Sales by cashier", "Sales", "Sales, bills and discounts per cashier.", S("sales", ["netSales", "transactions", "discounts"], ["cashier"])),
        new("sales-by-category", "Sales by category", "Sales", "Revenue and units per category.", S("sales", ["netSales", "quantity", "discounts"], ["category"])),
        new("top-items", "Top selling items", "Sales", "Best sellers by revenue.", S("sales", ["netSales", "quantity"], ["item"], 50)),
        new("customer-groups", "Sales by customer group", "Sales", "Retail vs wholesale and other groups.", S("sales", ["netSales", "customers", "transactions"], ["customerGroup"])),
        new("profit-by-category", "Profit by category", "Profit", "Revenue, cost, profit and margin per category.", S("sales", ["revenueExTax", "cost", "profit", "marginPercent"], ["category"])),
        new("profit-by-item", "Profit by item", "Profit", "Most and least profitable items.", S("sales", ["revenueExTax", "cost", "profit", "marginPercent", "quantity"], ["item"], 200)),
        new("payments-by-method", "Payments by method", "Money", "Cash, card, wallet, credit...", S("payments", ["amount", "payments"], ["method"])),
        new("tax-summary", "Tax summary", "Money", "Taxable revenue and tax per month.", S("sales", ["revenueExTax", "tax", "netSales"], ["month"])),
        new("discounts-and-voids", "Discounts and voids", "Control", "Voids, void rate and discounts per cashier.", S("bills", ["bills", "voids", "voidTotal", "voidRatePercent", "lineDiscounts", "billDiscounts"], ["cashier"])),
        new("returns-by-reason", "Returns by reason", "Control", "Why customers return items.", S("returns", ["refundTotal", "returns", "quantity"], ["reason"])),
        new("returns-by-item", "Most returned items", "Control", "Items returned most.", S("returns", ["refundTotal", "quantity"], ["item"], 100)),
        new("shift-over-short", "Shift over / short", "Control", "Cash differences per cashier.", S("shifts", ["shifts", "overShort", "shortages", "flaggedShifts"], ["cashier"])),
        new("loyalty", "Loyalty points", "Customers", "Points earned and redeemed per day.", S("bills", ["loyaltyEarned", "loyaltyRedeemed"], ["date"])),
        new("stock-by-category", "Stock by category", "Inventory", "On hand, value, low and out-of-stock items.", S("stock", ["onHand", "stockValue", "retailValue", "lowItems", "outOfStock"], ["category"])),
        new("purchases-by-supplier", "Purchases by supplier", "Purchasing", "Goods received per supplier.", S("purchases", ["purchaseValue", "quantity", "receipts"], ["supplier"])),
        new("credit-aging", "Customer credit aging", "Customers", "Who owes what, split by age (0-30, 31-60, 61-90, 90+ days).", null),
        new("slow-dead-stock", "Slow and dead stock", "Inventory", "Items in stock with no sales for 60+ days.", null),
        new("supplier-payables", "Supplier payables", "Purchasing", "What you owe each supplier and what is overdue.", null),
        new("approvals-summary", "Approvals summary", "Control", "Approval requests by type and outcome, with average decision time.", null)
    ];

    public async Task<ReportResultDto> RunAsync(string key, RunReportRequest r, CancellationToken ct)
    {
        var report = All.FirstOrDefault(x => x.Key == key) ?? throw new NotFoundException("Report", key);
        if (report.Spec is not null)
        {
            // Users without Products.ViewCost still get the report, minus cost/profit columns.
            var measures = report.Spec.Measures;
            if (!await HasAsync(Perms.ProductsViewCost, ct))
            {
                var costly = SemanticCatalog.Find(report.Spec.Dataset)!.Measures.Where(m => m.NeedsCost).Select(m => m.Key).ToHashSet();
                measures = measures.Where(m => !costly.Contains(m)).ToList();
                if (measures.Count == 0) throw new ForbiddenException("This report needs Products.ViewCost.");
            }
            var spec = report.Spec with
            {
                Measures = measures,
                TimeRange = r.TimeRange ?? report.Spec.TimeRange,
                StoreIds = r.StoreId is Guid s ? [s] : null,
                Limit = r.Limit ?? report.Spec.Limit
            };
            var (offset, _) = await engine.TenantOffsetAsync(ct);
            DateOnly? from = null, to = null;
            if (spec.Dataset != "stock") (from, to) = ReportEngine.ResolveRange(spec.TimeRange, offset);
            return await engine.RunAsync(spec, from is null ? report.Name : $"{report.Name} ({ReportEngine.Period(from, to)})", ct);
        }

        return key switch
        {
            "credit-aging" => await CreditAgingAsync(ct),
            "slow-dead-stock" => await SlowStockAsync(r, ct),
            "supplier-payables" => await PayablesAsync(ct),
            "approvals-summary" => await ApprovalsAsync(r, ct),
            _ => throw new NotFoundException("Report", key)
        };
    }

    // ------------------------------------------------------------------ special reports
    private async Task<ReportResultDto> CreditAgingAsync(CancellationToken ct)
    {
        await RequireAsync("Customers.View", ct);
        var customers = await db.Customers.AsNoTracking().Where(c => c.Balance > 0).OrderByDescending(c => c.Balance).Take(1000)
            .Select(c => new { c.Id, c.Name, c.Phone, c.Balance, c.CreditLimit }).ToListAsync(ct);
        var ids = customers.Select(c => c.Id).ToList();
        var debits = await db.CustomerLedger.AsNoTracking().Where(l => ids.Contains(l.CustomerId) && l.Debit > 0 && l.Type != LedgerEntryType.StoreCreditUsed)
            .Select(l => new { l.CustomerId, l.Date, l.Debit }).ToListAsync(ct);
        var lastPayments = await db.CustomerLedger.AsNoTracking().Where(l => ids.Contains(l.CustomerId) && l.Type == LedgerEntryType.PaymentReceived)
            .GroupBy(l => l.CustomerId).Select(g => new { g.Key, Last = g.Max(l => l.Date) }).ToDictionaryAsync(x => x.Key, x => x.Last, ct);

        var today = DateTime.UtcNow.Date;
        var rows = new List<object?[]>();
        decimal t0 = 0, t30 = 0, t60 = 0, t90 = 0;
        foreach (var c in customers)
        {
            // Payments clear the oldest debts first, so the unpaid balance sits in the newest debits.
            var buckets = new decimal[4];
            var left = c.Balance;
            foreach (var d in debits.Where(x => x.CustomerId == c.Id).OrderByDescending(x => x.Date))
            {
                if (left <= 0) break;
                var part = Math.Min(left, d.Debit);
                var age = (today - d.Date.Date).Days;
                buckets[age <= 30 ? 0 : age <= 60 ? 1 : age <= 90 ? 2 : 3] += part;
                left -= part;
            }
            buckets[3] += Math.Max(0, left); // opening balances with no dated debit count as oldest
            t0 += buckets[0]; t30 += buckets[1]; t60 += buckets[2]; t90 += buckets[3];
            rows.Add([c.Name, c.Phone, c.Balance, c.CreditLimit, buckets[0], buckets[1], buckets[2], buckets[3],
                lastPayments.TryGetValue(c.Id, out var lp) ? lp.ToString("yyyy-MM-dd") : null]);
        }

        return Result("Customer credit aging",
            [Col("customer", "Customer", "dimension", "text"), Col("phone", "Phone", "dimension", "text"), Col("balance", "Balance", "measure", "money"),
             Col("creditLimit", "Credit limit", "measure", "money"), Col("days0_30", "0-30 days", "measure", "money"), Col("days31_60", "31-60 days", "measure", "money"),
             Col("days61_90", "61-90 days", "measure", "money"), Col("days90plus", "90+ days", "measure", "money"), Col("lastPayment", "Last payment", "dimension", "date")],
            rows,
            new Dictionary<string, object?> { ["balance"] = customers.Sum(c => c.Balance), ["days0_30"] = t0, ["days31_60"] = t30, ["days61_90"] = t60, ["days90plus"] = t90 },
            "bar", "customer", ["balance"],
            ["Customers with a balance owed.", "Payments are applied to the oldest credit first; what remains is aged by sale date."]);
    }

    private async Task<ReportResultDto> SlowStockAsync(RunReportRequest r, CancellationToken ct)
    {
        await RequireAsync("Inventory.View", ct);
        var canCost = await HasAsync(Perms.ProductsViewCost, ct);
        var days = 60;
        var since = DateTime.UtcNow.AddDays(-days);
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);

        var levels = db.StockLevels.AsNoTracking().Where(l => l.Quantity > 0);
        if (r.StoreId is Guid sid) levels = levels.Where(l => l.StoreId == sid);
        else if (allowed is not null) levels = levels.Where(l => allowed.Contains(l.StoreId));

        var stocked = await levels.GroupBy(l => l.VariantId).Select(g => new { VariantId = g.Key, Qty = g.Sum(l => l.Quantity) }).ToListAsync(ct);
        var variantIds = stocked.Select(x => x.VariantId).ToList();

        SaleStatus[] sold = [SaleStatus.Completed, SaleStatus.PartiallyReturned, SaleStatus.Returned];
        var lastSold = new Dictionary<Guid, DateTime?>();
        foreach (var chunk in variantIds.Chunk(1000))
        {
            var part = await db.SaleLines.AsNoTracking().Where(l => chunk.Contains(l.VariantId))
                .Join(db.Sales.Where(s => sold.Contains(s.Status)), l => l.SaleId, s => s.Id, (l, s) => new { l.VariantId, s.CompletedAt })
                .GroupBy(x => x.VariantId).Select(g => new { g.Key, Last = g.Max(x => x.CompletedAt) }).ToListAsync(ct);
            foreach (var p in part) lastSold[p.Key] = p.Last;
        }

        var slowIds = stocked.Where(x => !lastSold.TryGetValue(x.VariantId, out var d) || d is null || d < since).Select(x => x.VariantId).ToList();
        var info = new Dictionary<Guid, (string Sku, string Name, string Category, decimal Cost)>();
        foreach (var chunk in slowIds.Chunk(1000))
        {
            var part = await db.ProductVariants.AsNoTracking().Where(v => chunk.Contains(v.Id))
                .Select(v => new { v.Id, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name,
                    Category = v.Product.Category != null ? v.Product.Category.Name : "(none)", v.CostPrice }).ToListAsync(ct);
            foreach (var v in part) info[v.Id] = (v.Sku, v.Name, v.Category, v.CostPrice);
        }

        var rows = stocked.Where(x => info.ContainsKey(x.VariantId))
            .Select(x => new { info[x.VariantId].Sku, info[x.VariantId].Name, info[x.VariantId].Category, x.Qty,
                Value = x.Qty * info[x.VariantId].Cost, LastSold = lastSold.GetValueOrDefault(x.VariantId) })
            .OrderByDescending(x => x.Value).Take(500).ToList();

        var today = DateTime.UtcNow;
        return Result($"Slow and dead stock (no sales for {days}+ days)",
            [Col("sku", "SKU", "dimension", "text"), Col("item", "Item", "dimension", "text"), Col("category", "Category", "dimension", "text"),
             Col("onHand", "On hand", "measure", "number"), Col("value", "Value at cost", "measure", "money"),
             Col("lastSold", "Last sold", "dimension", "date"), Col("daysSinceSale", "Days since sale", "measure", "number")],
            rows.Select(x => new object?[] { x.Sku, x.Name, x.Category, x.Qty, canCost ? Math.Round(x.Value, 2) : null,
                x.LastSold?.ToString("yyyy-MM-dd"), x.LastSold is DateTime d ? (int)(today - d).TotalDays : null }).ToList(),
            new Dictionary<string, object?> { ["onHand"] = rows.Sum(x => x.Qty), ["value"] = canCost ? Math.Round(rows.Sum(x => x.Value), 2) : null },
            "table", "item", ["value"],
            [$"Items with stock on hand and no sale in the last {days} days (or never sold).", "Sorted by stock value."]);
    }

    private async Task<ReportResultDto> PayablesAsync(CancellationToken ct)
    {
        await RequireAsync("Suppliers.View", ct);
        var today = DateTime.UtcNow;
        var suppliers = await db.Suppliers.AsNoTracking().Where(s => s.Balance > 0).OrderByDescending(s => s.Balance)
            .Select(s => new { s.Id, s.Name, s.Phone, s.Balance, s.PaymentTermsDays }).ToListAsync(ct);
        var ids = suppliers.Select(s => s.Id).ToList();
        var invoices = await db.SupplierLedger.AsNoTracking().Where(l => ids.Contains(l.SupplierId) && l.Type == SupplierLedgerType.Invoice)
            .Select(l => new { l.SupplierId, l.Credit, l.DueDate, l.Date }).ToListAsync(ct);

        var rows = suppliers.Select(s =>
        {
            // Unpaid amount sits in the newest invoices; whatever of it is past its due date is overdue.
            decimal left = s.Balance, overdue = 0;
            DateTime? oldestDue = null;
            foreach (var inv in invoices.Where(i => i.SupplierId == s.Id).OrderByDescending(i => i.Date))
            {
                if (left <= 0) break;
                var part = Math.Min(left, inv.Credit);
                var due = inv.DueDate ?? inv.Date.AddDays(s.PaymentTermsDays);
                if (due < today) { overdue += part; oldestDue = oldestDue is null || due < oldestDue ? due : oldestDue; }
                left -= part;
            }
            return new object?[] { s.Name, s.Phone, s.Balance, overdue + Math.Max(0, left), oldestDue?.ToString("yyyy-MM-dd") };
        }).ToList();

        return Result("Supplier payables",
            [Col("supplier", "Supplier", "dimension", "text"), Col("phone", "Phone", "dimension", "text"), Col("balance", "We owe", "measure", "money"),
             Col("overdue", "Overdue", "measure", "money"), Col("oldestDue", "Oldest due date", "dimension", "date")],
            rows, new Dictionary<string, object?> { ["balance"] = suppliers.Sum(s => s.Balance), ["overdue"] = rows.Sum(r => (decimal)r[3]!) },
            "bar", "supplier", ["balance", "overdue"],
            ["Suppliers we owe money to. Overdue = unpaid amount on invoices past their due date (payment terms)."]);
    }

    private async Task<ReportResultDto> ApprovalsAsync(RunReportRequest r, CancellationToken ct)
    {
        await RequireAsync("Workflows.View", ct);
        var (offset, _) = await engine.TenantOffsetAsync(ct);
        var (from, to) = ReportEngine.ResolveRange(r.TimeRange, offset);
        var f = from!.Value.ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);
        var t = to!.Value.AddDays(1).ToDateTime(TimeOnly.MinValue).AddMinutes(-offset);

        var rows = await db.ApprovalRequests.AsNoTracking().Where(a => a.CreatedAt >= f && a.CreatedAt < t)
            .GroupBy(a => new { a.Entity, a.Status })
            .Select(g => new
            {
                g.Key.Entity, g.Key.Status, Count = g.Count(),
                AvgHours = g.Where(a => a.DecidedAt != null).Average(a => (double?)EF.Functions.DateDiffMinute(a.CreatedAt, a.DecidedAt!.Value)) / 60.0,
                Escalated = g.Count(a => a.EscalatedAt != null)
            })
            .OrderBy(x => x.Entity).ThenBy(x => x.Status).ToListAsync(ct);

        return Result($"Approvals summary ({ReportEngine.Period(from, to)})",
            [Col("entity", "Document", "dimension", "text"), Col("status", "Outcome", "dimension", "text"), Col("requests", "Requests", "measure", "number"),
             Col("avgHours", "Avg hours to decide", "measure", "number"), Col("escalated", "Escalated", "measure", "number")],
            rows.Select(x => new object?[] { x.Entity, x.Status.ToString(), x.Count, x.AvgHours is double h ? Math.Round((decimal)h, 1) : null, x.Escalated }).ToList(),
            new Dictionary<string, object?> { ["requests"] = rows.Sum(x => x.Count), ["escalated"] = rows.Sum(x => x.Escalated) },
            "bar", "entity", ["requests"], ["Approval requests created by workflows in the period."]);
    }

    // ------------------------------------------------------------------ helpers
    private async Task<bool> HasAsync(string permission, CancellationToken ct)
        => me.UserId is Guid uid ? await permissions.HasPermissionAsync(uid, permission, ct) : me.TenantId is not null;

    private async Task RequireAsync(string permission, CancellationToken ct)
    {
        if (!await HasAsync(permission, ct)) throw new ForbiddenException($"This report needs {permission}.");
    }

    private static ReportColumnDto Col(string key, string label, string kind, string format) => new(key, label, kind, format);

    private static ReportResultDto Result(string title, List<ReportColumnDto> cols, List<object?[]> rows, Dictionary<string, object?> totals,
        string chart, string x, List<string> y, List<string> explain)
        => new(title, cols, rows, totals, null, new ChartSuggestionDto(rows.Count > 25 && chart != "table" ? "table" : chart, x, y), explain, false, 0, null, null);
}
