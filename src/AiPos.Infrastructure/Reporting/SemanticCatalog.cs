using AiPos.Domain.Enums;

namespace AiPos.Infrastructure.Reporting;

/// <summary>Format: text, date, month, number, money, percent.</summary>
public sealed record DimDef(string Key, string Label, string Sql, string Format = "text", bool Personal = false, string? Description = null);

public sealed record MeasureDef(string Key, string Label, string Sql, string Format, bool NeedsCost = false, string? Description = null);

/// <summary>
/// One reporting dataset: fixed joins and base conditions (always tenant-filtered), whitelisted dimensions and measures.
/// Queries are generated only from these pieces plus parameters, so neither users nor the AI can write SQL (AIR-02/03/04).
/// </summary>
public sealed record DatasetDef(
    string Key, string Label, string Description,
    string From, string Where,
    string? DateColumn, string StoreColumn, string Permission,
    IReadOnlyList<DimDef> Dims, IReadOnlyList<MeasureDef> Measures,
    IReadOnlyDictionary<CustomFieldEntity, string> CustomFieldAliases);

public static class SemanticCatalog
{
    /// <summary>Local date/time column made available by the CROSS APPLY in the query builder.</summary>
    public const string Local = "lt.LocalAt";

    private static readonly string[] SoldStatuses = ["'Completed'", "'PartiallyReturned'", "'Returned'"];
    private static readonly string Sold = $"({string.Join(",", SoldStatuses)})";

    public static readonly IReadOnlyList<DimDef> DateDims =
    [
        new("date", "Date", $"CAST({Local} AS date)", "date"),
        new("week", "Week starting", $"DATEADD(day, -((DATEPART(weekday, {Local}) + @@DATEFIRST - 2) % 7), CAST({Local} AS date))", "date"),
        new("month", "Month", $"DATEFROMPARTS(YEAR({Local}), MONTH({Local}), 1)", "month"),
        new("year", "Year", $"YEAR({Local})", "number"),
        new("hour", "Hour of day", $"DATEPART(hour, {Local})", "number"),
        new("weekday", "Day of week",
            $"CASE (DATEPART(weekday, {Local}) + @@DATEFIRST - 2) % 7 WHEN 0 THEN '1 Mon' WHEN 1 THEN '2 Tue' WHEN 2 THEN '3 Wed' WHEN 3 THEN '4 Thu' WHEN 4 THEN '5 Fri' WHEN 5 THEN '6 Sat' ELSE '7 Sun' END")
    ];

    public static readonly IReadOnlySet<string> DateLikeDims = new HashSet<string> { "date", "week", "month", "year" };

    private static readonly DimDef Store = new("store", "Store", "st.Name");

    public static readonly IReadOnlyList<DatasetDef> Datasets =
    [
        new("sales", "Sales (items)", "Every item sold: revenue, discounts, tax, quantity, cost and profit by product, category, store, cashier, customer and time.",
            """
            FROM SaleLines l
            JOIN Sales s ON s.Id = l.SaleId
            JOIN Products p ON p.Id = l.ProductId
            JOIN ProductVariants v ON v.Id = l.VariantId
            LEFT JOIN Categories c ON c.Id = p.CategoryId
            LEFT JOIN Brands b ON b.Id = p.BrandId
            JOIN Stores st ON st.Id = s.StoreId
            LEFT JOIN Customers cu ON cu.Id = s.CustomerId
            """,
            $"l.TenantId = @tenantId AND l.IsDeleted = 0 AND s.IsDeleted = 0 AND s.Status IN {Sold}",
            "s.CompletedAt", "s.StoreId", "Reports.View",
            [
                Store,
                new("cashier", "Cashier", "s.CashierName"),
                new("category", "Category", "ISNULL(c.Name, '(none)')"),
                new("brand", "Brand", "ISNULL(b.Name, '(none)')"),
                new("product", "Product", "p.Name"),
                new("item", "Item (variant)", "l.Name"),
                new("sku", "SKU", "l.Sku"),
                new("productType", "Product type", "p.Type"),
                new("customer", "Customer", "ISNULL(cu.Name, 'Walk-in')", Personal: true),
                new("customerGroup", "Customer group", "ISNULL(cu.CustomerGroup, '(none)')"),
                new("city", "Customer city", "ISNULL(cu.City, '(unknown)')"),
                new("priceOverridden", "Price changed at register", "CASE WHEN l.PriceOverridden = 1 THEN 'Yes' ELSE 'No' END")
            ],
            [
                new("netSales", "Net sales", "SUM(l.NetTotal)", "money", Description: "What customers paid, after discounts, incl. tax"),
                new("grossSales", "Gross sales", "SUM(l.UnitPrice * l.Quantity)", "money", Description: "Before discounts"),
                new("discounts", "Discounts", "SUM(l.DiscountAmount + l.PromotionDiscount + l.BillDiscountShare)", "money"),
                new("tax", "Tax", "SUM(l.TaxAmount)", "money"),
                new("revenueExTax", "Revenue excl. tax", "SUM(l.NetTotal - l.TaxAmount)", "money"),
                new("quantity", "Units sold", "SUM(l.Quantity)", "number"),
                new("returnedQuantity", "Units returned", "SUM(l.ReturnedQuantity)", "number"),
                new("cost", "Cost of goods", "SUM(l.UnitCost * l.Quantity)", "money", NeedsCost: true),
                new("profit", "Gross profit", "SUM(l.NetTotal - l.TaxAmount - l.UnitCost * l.Quantity)", "money", NeedsCost: true),
                new("marginPercent", "Margin %", "CAST(100.0 * SUM(l.NetTotal - l.TaxAmount - l.UnitCost * l.Quantity) / NULLIF(SUM(l.NetTotal - l.TaxAmount), 0) AS decimal(9,2))", "percent", NeedsCost: true),
                new("transactions", "Bills", "COUNT(DISTINCT l.SaleId)", "number"),
                new("averageBasket", "Average bill", "SUM(l.NetTotal) / NULLIF(COUNT(DISTINCT l.SaleId), 0)", "money"),
                new("averagePrice", "Average unit price", "SUM(l.NetTotal) / NULLIF(SUM(l.Quantity), 0)", "money"),
                new("customers", "Customers", "COUNT(DISTINCT s.CustomerId)", "number")
            ],
            new Dictionary<CustomFieldEntity, string>
            {
                [CustomFieldEntity.Product] = "p", [CustomFieldEntity.ProductVariant] = "v", [CustomFieldEntity.Category] = "c",
                [CustomFieldEntity.Brand] = "b", [CustomFieldEntity.Store] = "st", [CustomFieldEntity.Customer] = "cu",
                [CustomFieldEntity.Sale] = "s", [CustomFieldEntity.SaleLine] = "l"
            }),

        new("bills", "Bills", "One row per bill: totals, voids, bill discounts, rounding, returns and loyalty by cashier, store, customer and time.",
            """
            FROM Sales s
            JOIN Stores st ON st.Id = s.StoreId
            LEFT JOIN Customers cu ON cu.Id = s.CustomerId
            """,
            "s.TenantId = @tenantId AND s.IsDeleted = 0 AND s.Status <> 'Held'",
            "ISNULL(s.CompletedAt, s.CreatedAt)", "s.StoreId", "Reports.View",
            [
                Store,
                new("cashier", "Cashier", "s.CashierName"),
                new("status", "Status", "s.Status"),
                new("customer", "Customer", "ISNULL(cu.Name, 'Walk-in')", Personal: true),
                new("customerGroup", "Customer group", "ISNULL(cu.CustomerGroup, '(none)')"),
                new("coupon", "Coupon", "ISNULL(s.CouponCode, '(none)')"),
                new("offline", "Rung up offline", "CASE WHEN s.IsOffline = 1 THEN 'Yes' ELSE 'No' END")
            ],
            [
                new("bills", "Bills", "COUNT(*)", "number"),
                new("netSales", "Net sales", "SUM(CASE WHEN s.Status <> 'Voided' THEN s.Total ELSE 0 END)", "money"),
                new("voids", "Voided bills", "SUM(CASE WHEN s.Status = 'Voided' THEN 1 ELSE 0 END)", "number"),
                new("voidTotal", "Voided amount", "SUM(CASE WHEN s.Status = 'Voided' THEN s.Total ELSE 0 END)", "money"),
                new("voidRatePercent", "Void rate %", "CAST(100.0 * SUM(CASE WHEN s.Status = 'Voided' THEN 1 ELSE 0 END) / NULLIF(COUNT(*), 0) AS decimal(9,2))", "percent"),
                new("lineDiscounts", "Item discounts", "SUM(CASE WHEN s.Status <> 'Voided' THEN s.LineDiscountTotal ELSE 0 END)", "money"),
                new("billDiscounts", "Bill discounts", "SUM(CASE WHEN s.Status <> 'Voided' THEN s.BillDiscount ELSE 0 END)", "money"),
                new("rounding", "Rounding", "SUM(s.Rounding)", "money"),
                new("returnedTotal", "Returned amount", "SUM(s.ReturnedTotal)", "money"),
                new("loyaltyEarned", "Points earned", "SUM(s.LoyaltyEarned)", "number"),
                new("loyaltyRedeemed", "Points redeemed", "SUM(s.LoyaltyRedeemed)", "number"),
                new("averageBill", "Average bill", "AVG(CASE WHEN s.Status <> 'Voided' THEN s.Total END)", "money")
            ],
            new Dictionary<CustomFieldEntity, string> { [CustomFieldEntity.Sale] = "s", [CustomFieldEntity.Customer] = "cu", [CustomFieldEntity.Store] = "st" }),

        new("payments", "Payments", "Money received by payment method (cash, card, wallet, credit...).",
            """
            FROM SalePayments pay
            JOIN Sales s ON s.Id = pay.SaleId
            JOIN Stores st ON st.Id = s.StoreId
            """,
            $"pay.TenantId = @tenantId AND pay.IsDeleted = 0 AND s.IsDeleted = 0 AND s.Status IN {Sold}",
            "s.CompletedAt", "s.StoreId", "Reports.View",
            [Store, new("method", "Payment method", "pay.Method"), new("cashier", "Cashier", "s.CashierName")],
            [
                new("amount", "Amount", "SUM(pay.Amount)", "money"),
                new("payments", "Payments", "COUNT(*)", "number"),
                new("change", "Change given", "SUM(pay.Change)", "money")
            ],
            new Dictionary<CustomFieldEntity, string>()),

        new("returns", "Customer returns", "Refunds by reason, method, item, category, store and who processed them.",
            """
            FROM SaleReturnLines rl
            JOIN SaleReturns r ON r.Id = rl.ReturnId
            JOIN Stores st ON st.Id = r.StoreId
            JOIN Products p ON p.Id = rl.ProductId
            LEFT JOIN Categories c ON c.Id = p.CategoryId
            """,
            "rl.TenantId = @tenantId AND rl.IsDeleted = 0 AND r.IsDeleted = 0 AND r.IsVoid = 0",
            "r.Date", "r.StoreId", "Reports.View",
            [
                Store,
                new("reason", "Reason", "r.Reason"),
                new("refundMethod", "Refund method", "r.RefundPaymentMethod"),
                new("processedBy", "Processed by", "r.ProcessedByName"),
                new("disposition", "Condition", "rl.Disposition"),
                new("withReceipt", "With receipt", "CASE WHEN r.OriginalSaleId IS NULL THEN 'No' ELSE 'Yes' END"),
                new("category", "Category", "ISNULL(c.Name, '(none)')"),
                new("product", "Product", "p.Name"),
                new("item", "Item", "rl.Name"),
                new("sku", "SKU", "rl.Sku")
            ],
            [
                new("refundTotal", "Refunded", "SUM(rl.LineTotal)", "money"),
                new("quantity", "Units returned", "SUM(rl.Quantity)", "number"),
                new("returns", "Returns", "COUNT(DISTINCT r.Id)", "number"),
                new("costReturned", "Cost returned", "SUM(rl.UnitCost * rl.Quantity)", "money", NeedsCost: true)
            ],
            new Dictionary<CustomFieldEntity, string> { [CustomFieldEntity.Product] = "p", [CustomFieldEntity.Category] = "c", [CustomFieldEntity.Store] = "st" }),

        new("stock", "Stock on hand", "Current stock per store and item: quantity, value at cost and retail, low and out-of-stock counts. No time period.",
            """
            FROM StockLevels sl
            JOIN ProductVariants v ON v.Id = sl.VariantId
            JOIN Products p ON p.Id = v.ProductId
            LEFT JOIN Categories c ON c.Id = p.CategoryId
            LEFT JOIN Brands b ON b.Id = p.BrandId
            JOIN Stores st ON st.Id = sl.StoreId
            """,
            "sl.TenantId = @tenantId AND sl.IsDeleted = 0 AND v.IsDeleted = 0 AND p.IsDeleted = 0 AND p.TrackStock = 1",
            null, "sl.StoreId", "Inventory.View",
            [
                Store,
                new("category", "Category", "ISNULL(c.Name, '(none)')"),
                new("brand", "Brand", "ISNULL(b.Name, '(none)')"),
                new("product", "Product", "p.Name"),
                new("item", "Item", "CASE WHEN v.Name IS NULL THEN p.Name ELSE p.Name + ' ' + v.Name END"),
                new("sku", "SKU", "v.Sku"),
                new("stockStatus", "Stock status", "CASE WHEN sl.Quantity <= 0 THEN 'Out' WHEN sl.ReorderLevel > 0 AND sl.Quantity <= sl.ReorderLevel THEN 'Low' ELSE 'OK' END")
            ],
            [
                new("onHand", "On hand", "SUM(sl.Quantity)", "number"),
                new("stockValue", "Value at cost", "SUM(sl.Quantity * v.CostPrice)", "money", NeedsCost: true),
                new("retailValue", "Value at price", "SUM(sl.Quantity * v.SalePrice)", "money"),
                new("items", "Items", "COUNT(DISTINCT sl.VariantId)", "number"),
                new("lowItems", "Low-stock items", "SUM(CASE WHEN sl.ReorderLevel > 0 AND sl.Quantity <= sl.ReorderLevel AND sl.Quantity > 0 THEN 1 ELSE 0 END)", "number"),
                new("outOfStock", "Out-of-stock items", "SUM(CASE WHEN sl.Quantity <= 0 THEN 1 ELSE 0 END)", "number")
            ],
            new Dictionary<CustomFieldEntity, string>
            {
                [CustomFieldEntity.Product] = "p", [CustomFieldEntity.ProductVariant] = "v", [CustomFieldEntity.Category] = "c",
                [CustomFieldEntity.Brand] = "b", [CustomFieldEntity.Store] = "st"
            }),

        new("purchases", "Purchases (goods received)", "Goods received from suppliers: value, quantity and average cost by supplier, item, category and store.",
            """
            FROM GoodsReceiptLines gl
            JOIN GoodsReceipts g ON g.Id = gl.ReceiptId
            JOIN Suppliers su ON su.Id = g.SupplierId
            JOIN Stores st ON st.Id = g.StoreId
            JOIN ProductVariants v ON v.Id = gl.VariantId
            JOIN Products p ON p.Id = v.ProductId
            LEFT JOIN Categories c ON c.Id = p.CategoryId
            """,
            "gl.TenantId = @tenantId AND gl.IsDeleted = 0 AND g.IsDeleted = 0",
            "g.ReceivedAt", "g.StoreId", "Purchasing.View",
            [
                Store,
                new("supplier", "Supplier", "su.Name"),
                new("category", "Category", "ISNULL(c.Name, '(none)')"),
                new("product", "Product", "p.Name"),
                new("item", "Item", "gl.Name"),
                new("sku", "SKU", "gl.Sku")
            ],
            [
                new("purchaseValue", "Purchase value", "SUM(gl.LineTotal)", "money", NeedsCost: true),
                new("quantity", "Units received", "SUM(gl.Quantity)", "number"),
                new("receipts", "Deliveries", "COUNT(DISTINCT g.Id)", "number"),
                new("averageCost", "Average cost", "SUM(gl.LineTotal) / NULLIF(SUM(gl.Quantity), 0)", "money", NeedsCost: true)
            ],
            new Dictionary<CustomFieldEntity, string> { [CustomFieldEntity.Supplier] = "su", [CustomFieldEntity.Product] = "p", [CustomFieldEntity.Category] = "c" }),

        new("shifts", "Shifts and cash", "Shifts per register and cashier: over/short, shortages, flagged shifts, opening float.",
            """
            FROM Shifts sh
            JOIN Registers rg ON rg.Id = sh.RegisterId
            JOIN Stores st ON st.Id = sh.StoreId
            """,
            "sh.TenantId = @tenantId AND sh.IsDeleted = 0",
            "sh.OpenedAt", "sh.StoreId", "Shifts.View",
            [
                Store,
                new("register", "Register", "rg.Name"),
                new("cashier", "Cashier", "sh.UserName"),
                new("status", "Status", "sh.Status"),
                new("flagged", "Flagged for review", "CASE WHEN sh.RequiresReview = 1 THEN 'Yes' ELSE 'No' END")
            ],
            [
                new("shifts", "Shifts", "COUNT(*)", "number"),
                new("overShort", "Over / short", "SUM(ISNULL(sh.OverShort, 0))", "money"),
                new("shortages", "Cash short", "SUM(CASE WHEN sh.OverShort < 0 THEN -sh.OverShort ELSE 0 END)", "money"),
                new("overages", "Cash over", "SUM(CASE WHEN sh.OverShort > 0 THEN sh.OverShort ELSE 0 END)", "money"),
                new("flaggedShifts", "Flagged shifts", "SUM(CASE WHEN sh.RequiresReview = 1 THEN 1 ELSE 0 END)", "number"),
                new("openingFloat", "Opening float", "SUM(sh.OpeningFloat)", "money")
            ],
            new Dictionary<CustomFieldEntity, string>()),

        // Phase 6: latest demand forecast per item and store ("which items will run out next week?")
        new("forecast", "Demand forecast", "Latest forecast per store and item: expected sales next 7/28 days, stock cover, run-out date and risk. No time period.",
            """
            FROM ItemForecasts f
            JOIN ProductVariants v ON v.Id = f.VariantId
            JOIN Products p ON p.Id = v.ProductId
            LEFT JOIN Categories c ON c.Id = p.CategoryId
            LEFT JOIN Brands b ON b.Id = p.BrandId
            JOIN Stores st ON st.Id = f.StoreId
            LEFT JOIN Suppliers su ON su.Id = f.SupplierId
            """,
            "f.TenantId = @tenantId AND f.IsDeleted = 0",
            null, "f.StoreId", "Inventory.View",
            [
                Store,
                new("category", "Category", "ISNULL(c.Name, '(none)')"),
                new("brand", "Brand", "ISNULL(b.Name, '(none)')"),
                new("item", "Item", "CASE WHEN v.Name IS NULL THEN p.Name ELSE p.Name + ' ' + v.Name END"),
                new("sku", "SKU", "v.Sku"),
                new("supplier", "Supplier", "ISNULL(su.Name, '(none)')"),
                new("abcClass", "ABC class", "f.AbcClass", Description: "A = top 80% of revenue, B = next 15%, C = rest"),
                new("method", "Forecast method", "f.Method"),
                new("stockoutDate", "Runs out on", "f.StockoutDate", "date"),
                new("risk", "Stock risk", "CASE WHEN f.StockoutDate IS NOT NULL AND f.StockoutDate <= DATEADD(day, f.LeadTimeDays, CAST(DATEADD(minute, @tzOffset, SYSUTCDATETIME()) AS date)) AND f.OnOrder = 0 THEN 'Runs out before delivery' " +
                    "WHEN f.StockoutDate IS NOT NULL AND f.StockoutDate <= DATEADD(day, 14, CAST(DATEADD(minute, @tzOffset, SYSUTCDATETIME()) AS date)) THEN 'Runs out within 14 days' " +
                    "WHEN f.DaysOfCover > 90 THEN 'Overstock' ELSE 'OK' END",
                    Description: "Runs out before delivery | Runs out within 14 days | Overstock | OK")
            ],
            [
                new("next7", "Expected sales next 7 days", "SUM(f.Next7)", "number"),
                new("next28", "Expected sales next 28 days", "SUM(f.Next28)", "number"),
                new("forecastRevenue", "Expected revenue next 28 days", "SUM(f.Next28 * v.SalePrice)", "money"),
                new("dailyAverage", "Expected sales per day", "SUM(f.DailyAverage)", "number"),
                new("onHand", "On hand", "SUM(f.OnHand)", "number"),
                new("onOrder", "On order", "SUM(f.OnOrder)", "number"),
                new("daysOfCover", "Days of cover", "SUM(f.OnHand) / NULLIF(SUM(f.DailyAverage), 0)", "number", Description: "how many days current stock lasts"),
                new("items", "Items", "COUNT(*)", "number"),
                new("itemsRunningOut", "Items running out within 14 days", "SUM(CASE WHEN f.StockoutDate IS NOT NULL AND f.StockoutDate <= DATEADD(day, 14, CAST(DATEADD(minute, @tzOffset, SYSUTCDATETIME()) AS date)) THEN 1 ELSE 0 END)", "number"),
                new("forecastError", "Forecast error %", "AVG(f.WapePercent)", "percent", Description: "average back-test error; lower is better")
            ],
            new Dictionary<CustomFieldEntity, string> { [CustomFieldEntity.Product] = "p", [CustomFieldEntity.Category] = "c", [CustomFieldEntity.Store] = "st" })
    ];

    public static DatasetDef? Find(string key) => Datasets.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
}
