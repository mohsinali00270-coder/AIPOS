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
using AiPos.Infrastructure.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Integrations;

public sealed record ShopOrder(string ExternalId, string Number, DateTime CreatedAt, decimal Total, IReadOnlyList<ShopOrderLine> Lines);
public sealed record ShopOrderLine(string? Sku, string Name, decimal Quantity, decimal UnitPrice);
public sealed record ShopItem(string ProductId, string? VariantId, string? InventoryItemId);
public sealed record ShopSyncResultDto(int StockPushed, int PricesPushed, int OrdersImported, int OrdersFailed, IReadOnlyList<string> Problems);

/// <summary>One online shop platform.</summary>
public interface IShopClient
{
    IntegrationProvider Provider { get; }
    Task<ShopItem?> FindBySkuAsync(ResolvedConnection c, string sku, CancellationToken ct);
    Task<string?> SetStockAsync(ResolvedConnection c, ShopItem item, decimal quantity, CancellationToken ct);
    Task<string?> SetPriceAsync(ResolvedConnection c, ShopItem item, decimal price, CancellationToken ct);
    Task<IReadOnlyList<ShopOrder>> OrdersSinceAsync(ResolvedConnection c, DateTime since, CancellationToken ct);
}

/// <summary>WooCommerce REST API v3 (consumer key/secret over HTTPS).</summary>
public sealed class WooCommerceClient(IntegrationHttp http) : IShopClient
{
    public IntegrationProvider Provider => IntegrationProvider.WooCommerce;

    private static string Api(ResolvedConnection c) => c.Require("SiteUrl").TrimEnd('/') + "/wp-json/wc/v3";

    private static HttpRequestMessage Req(ResolvedConnection c, HttpMethod method, string path, JsonObject? body = null)
    {
        var url = Api(c) + path;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new BadRequestException("The WooCommerce shop must use https.");
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c.RequireSecret("ConsumerKey")}:{c.RequireSecret("ConsumerSecret")}")));
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return req;
    }

    public async Task<ShopItem?> FindBySkuAsync(ResolvedConnection c, string sku, CancellationToken ct)
    {
        using var req = Req(c, HttpMethod.Get, $"/products?sku={Uri.EscapeDataString(sku)}");
        var r = await http.SendAsync("WooCommerce", "find-sku", req, null, sku, false, ct);
        if (!r.Success) return null;
        var arr = JsonNode.Parse(r.Body) as JsonArray;
        var p = arr?.FirstOrDefault();
        if (p is null) return null;
        var id = p["id"]!.ToString();
        var parent = p["parent_id"]?.GetValue<long>() ?? 0;
        // A variation is updated through its parent product.
        return parent > 0 ? new ShopItem(parent.ToString(CultureInfo.InvariantCulture), id, null) : new ShopItem(id, null, null);
    }

    private static string Path(ShopItem item) => item.VariantId is null ? $"/products/{item.ProductId}" : $"/products/{item.ProductId}/variations/{item.VariantId}";

    public async Task<string?> SetStockAsync(ResolvedConnection c, ShopItem item, decimal quantity, CancellationToken ct)
    {
        using var req = Req(c, HttpMethod.Put, Path(item), new JsonObject { ["manage_stock"] = true, ["stock_quantity"] = (long)Math.Floor(Math.Max(0, quantity)) });
        var r = await http.SendAsync("WooCommerce", "set-stock", req, null, item.ProductId, false, ct);
        return r.Success ? null : r.Error;
    }

    public async Task<string?> SetPriceAsync(ResolvedConnection c, ShopItem item, decimal price, CancellationToken ct)
    {
        using var req = Req(c, HttpMethod.Put, Path(item), new JsonObject { ["regular_price"] = price.ToString("0.00", CultureInfo.InvariantCulture) });
        var r = await http.SendAsync("WooCommerce", "set-price", req, null, item.ProductId, false, ct);
        return r.Success ? null : r.Error;
    }

    public async Task<IReadOnlyList<ShopOrder>> OrdersSinceAsync(ResolvedConnection c, DateTime since, CancellationToken ct)
    {
        var statuses = Uri.EscapeDataString(c.Get("OrderStatuses") ?? "processing,completed");
        using var req = Req(c, HttpMethod.Get, $"/orders?after={since:yyyy-MM-ddTHH:mm:ss}&status={statuses}&per_page=50&orderby=date&order=asc&dates_are_gmt=true");
        var r = await http.SendAsync("WooCommerce", "orders", req, null, null, false, ct);
        if (!r.Success) throw new BadRequestException($"WooCommerce orders: {r.Error}");
        var list = new List<ShopOrder>();
        foreach (var o in JsonNode.Parse(r.Body) as JsonArray ?? new JsonArray())
        {
            if (o is null) continue;
            var lines = (o["line_items"] as JsonArray ?? new JsonArray()).Where(l => l is not null).Select(l => new ShopOrderLine(
                l!["sku"]?.GetValue<string>(), l["name"]?.GetValue<string>() ?? "", Dec(l["quantity"]),
                Dec(l["quantity"]) == 0 ? 0 : Dec(l["total"]) / Dec(l["quantity"]) + Dec(l["total_tax"]) / Dec(l["quantity"]))).ToList();
            var created = DateTime.SpecifyKind(DateTime.Parse(o["date_created_gmt"]!.GetValue<string>(), CultureInfo.InvariantCulture), DateTimeKind.Utc);
            list.Add(new ShopOrder(o["id"]!.ToString(), o["number"]?.ToString() ?? o["id"]!.ToString(), created, Dec(o["total"]), lines));
        }
        return list;
    }

    private static decimal Dec(JsonNode? n) => n is null ? 0 : decimal.TryParse(n.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0;
}

/// <summary>Shopify GraphQL Admin API. inventorySetQuantities needs an idempotency key and changeFromQuantity from 2026-04.</summary>
public sealed class ShopifyClient(IntegrationHttp http) : IShopClient
{
    public const string DefaultApiVersion = "2026-10";
    public IntegrationProvider Provider => IntegrationProvider.Shopify;

    private async Task<JsonNode?> GraphQlAsync(ResolvedConnection c, string operation, string query, JsonObject variables, CancellationToken ct)
    {
        var domain = c.Require("ShopDomain").Replace("https://", "").TrimEnd('/');
        if (!domain.EndsWith(".myshopify.com", StringComparison.OrdinalIgnoreCase)) throw new BadRequestException("Use the shop's .myshopify.com domain.");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://{domain}/admin/api/{c.Get("ApiVersion") ?? DefaultApiVersion}/graphql.json")
        {
            Content = new StringContent(new JsonObject { ["query"] = query, ["variables"] = variables }.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-Shopify-Access-Token", c.RequireSecret("AccessToken"));
        var r = await http.SendAsync("Shopify", operation, req, null, null, false, ct);
        if (!r.Success) throw new BadRequestException($"Shopify {operation}: {r.Error}");
        var root = JsonNode.Parse(r.Body);
        if (root?["errors"] is JsonArray { Count: > 0 } errors) throw new BadRequestException($"Shopify {operation}: {errors[0]?["message"]}");
        return root?["data"];
    }

    public async Task<ShopItem?> FindBySkuAsync(ResolvedConnection c, string sku, CancellationToken ct)
    {
        const string q = "query($q: String!) { productVariants(first: 1, query: $q) { nodes { id product { id } inventoryItem { id } } } }";
        var data = await GraphQlAsync(c, "find-sku", q, new JsonObject { ["q"] = $"sku:\"{sku.Replace("\"", "")}\"" }, ct);
        var n = (data?["productVariants"]?["nodes"] as JsonArray)?.FirstOrDefault();
        return n is null ? null : new ShopItem(n["product"]!["id"]!.GetValue<string>(), n["id"]!.GetValue<string>(), n["inventoryItem"]?["id"]?.GetValue<string>());
    }

    public async Task<string?> SetStockAsync(ResolvedConnection c, ShopItem item, decimal quantity, CancellationToken ct)
    {
        if (item.InventoryItemId is null) return "No inventory item for this variant.";
        const string m = """
            mutation set($input: InventorySetQuantitiesInput!, $key: String!) {
              inventorySetQuantities(input: $input) @idempotent(key: $key) { userErrors { code field message } }
            }
            """;
        var vars = new JsonObject
        {
            ["key"] = Guid.NewGuid().ToString(),
            ["input"] = new JsonObject
            {
                ["name"] = "available",
                ["reason"] = "correction",
                ["referenceDocumentUri"] = "aipos://stock-sync",
                ["quantities"] = new JsonArray(new JsonObject
                {
                    ["inventoryItemId"] = item.InventoryItemId,
                    ["locationId"] = c.Require("LocationId"),
                    ["quantity"] = (long)Math.Floor(Math.Max(0, quantity)),
                    ["changeFromQuantity"] = null // the POS is the source of truth for stock
                })
            }
        };
        var data = await GraphQlAsync(c, "set-stock", m, vars, ct);
        return (data?["inventorySetQuantities"]?["userErrors"] as JsonArray)?.FirstOrDefault()?["message"]?.GetValue<string>();
    }

    public async Task<string?> SetPriceAsync(ResolvedConnection c, ShopItem item, decimal price, CancellationToken ct)
    {
        const string m = """
            mutation price($productId: ID!, $variants: [ProductVariantsBulkInput!]!) {
              productVariantsBulkUpdate(productId: $productId, variants: $variants) { userErrors { field message } }
            }
            """;
        var vars = new JsonObject
        {
            ["productId"] = item.ProductId,
            ["variants"] = new JsonArray(new JsonObject { ["id"] = item.VariantId, ["price"] = price.ToString("0.00", CultureInfo.InvariantCulture) })
        };
        var data = await GraphQlAsync(c, "set-price", m, vars, ct);
        return (data?["productVariantsBulkUpdate"]?["userErrors"] as JsonArray)?.FirstOrDefault()?["message"]?.GetValue<string>();
    }

    public async Task<IReadOnlyList<ShopOrder>> OrdersSinceAsync(ResolvedConnection c, DateTime since, CancellationToken ct)
    {
        const string q = """
            query($q: String!) {
              orders(first: 50, sortKey: CREATED_AT, query: $q) {
                nodes {
                  id name createdAt
                  totalPriceSet { shopMoney { amount } }
                  lineItems(first: 100) { nodes { sku name quantity discountedUnitPriceAfterAllDiscountsSet { shopMoney { amount } } } }
                }
              }
            }
            """;
        var data = await GraphQlAsync(c, "orders", q, new JsonObject { ["q"] = $"created_at:>'{since:yyyy-MM-ddTHH:mm:ssZ}' financial_status:paid" }, ct);
        var list = new List<ShopOrder>();
        foreach (var o in data?["orders"]?["nodes"] as JsonArray ?? new JsonArray())
        {
            if (o is null) continue;
            var lines = (o["lineItems"]?["nodes"] as JsonArray ?? new JsonArray()).Where(l => l is not null).Select(l => new ShopOrderLine(
                l!["sku"]?.GetValue<string>(), l["name"]?.GetValue<string>() ?? "", l["quantity"]?.GetValue<int>() ?? 0,
                Dec(l["discountedUnitPriceAfterAllDiscountsSet"]?["shopMoney"]?["amount"]))).ToList();
            list.Add(new ShopOrder(o["id"]!.GetValue<string>(), o["name"]?.GetValue<string>() ?? "", o["createdAt"]!.GetValue<DateTime>().ToUniversalTime(),
                Dec(o["totalPriceSet"]?["shopMoney"]?["amount"]), lines));
        }
        return list;
    }

    private static decimal Dec(JsonNode? n) => n is null ? 0 : decimal.TryParse(n.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0;
}

/// <summary>
/// Keeps online shops in step with the POS (9.3): pushes stock (and optionally prices) for the fulfilment store and
/// imports online orders as sales on the "Online" register, deducting stock. Each shop order is imported once.
/// </summary>
public sealed class EcommerceService(
    AppDbContext db,
    ICurrentUser me,
    IntegrationStore store,
    IEnumerable<IShopClient> clients,
    PosAtomic atomic,
    ServiceAccounts accounts,
    WorkflowEngine workflows,
    ILogger<EcommerceService> log)
{
    public static readonly IntegrationProvider[] Shops = [IntegrationProvider.WooCommerce, IntegrationProvider.Shopify];

    public async Task<ShopSyncResultDto> SyncAsync(IntegrationProvider provider, bool stock, bool orders, bool allItems, CancellationToken ct)
    {
        var c = await store.GetAsync(provider, enabledOnly: true, ct) ?? throw new BadRequestException($"{provider} is not set up.");
        var client = clients.First(x => x.Provider == provider);
        var problems = new List<string>();
        int pushed = 0, prices = 0, imported = 0, failed = 0;

        if (stock && c.Flag("PushStock", true)) (pushed, prices) = await PushAsync(c, client, allItems, problems, ct);
        if (orders && c.Flag("ImportOrders", true)) (imported, failed) = await ImportAsync(c, client, problems, ct);

        await store.MarkAsync(provider, problems.Count == 0, problems.FirstOrDefault(), ct);
        return new ShopSyncResultDto(pushed, prices, imported, failed, problems.Take(50).ToList());
    }

    // ------------------------------------------------------------------ stock and prices
    private async Task<(int Stock, int Prices)> PushAsync(ResolvedConnection c, IShopClient client, bool allItems, List<string> problems, CancellationToken ct)
    {
        var storeId = c.GuidOf("StoreId") ?? throw new BadRequestException("Choose the store that fulfils online orders.");
        var pushPrices = c.Flag("PushPrices");
        var links = await db.ExternalProductLinks.Where(l => l.Provider == client.Provider).ToDictionaryAsync(l => l.VariantId, ct);
        var items = await db.ProductVariants.AsNoTracking().Where(v => v.IsActive && v.Product.IsActive && v.Product.TrackStock && v.Sku != "")
            .Select(v => new { v.Id, v.Sku, v.SalePrice, Qty = db.StockLevels.Where(l => l.StoreId == storeId && l.VariantId == v.Id).Select(l => (decimal?)l.Quantity).FirstOrDefault() ?? 0 })
            .ToListAsync(ct);

        int stock = 0, priceCount = 0, lookups = 0;
        foreach (var i in items)
        {
            links.TryGetValue(i.Id, out var link);
            if (!allItems && link is not null && link.LastPushedQuantity == i.Qty) continue; // nothing changed
            if (link is null)
            {
                if (lookups++ >= 100) break; // find at most 100 new items per run (API limits)
                var found = await client.FindBySkuAsync(c, i.Sku, ct);
                if (found is null) continue; // not sold online
                link = new ExternalProductLink
                {
                    Id = Guid.NewGuid(), Provider = client.Provider, VariantId = i.Id, ExternalProductId = found.ProductId,
                    ExternalVariantId = found.VariantId, ExternalInventoryItemId = found.InventoryItemId
                };
                db.ExternalProductLinks.Add(link);
                links[i.Id] = link;
            }
            var item = new ShopItem(link.ExternalProductId, link.ExternalVariantId, link.ExternalInventoryItemId);
            var changed = allItems || link.LastPushedQuantity != i.Qty;
            if (changed)
            {
                if (await client.SetStockAsync(c, item, i.Qty, ct) is { } err) problems.Add($"{i.Sku}: {err}");
                else { link.LastPushedQuantity = i.Qty; link.LastPushedAt = DateTime.UtcNow; stock++; }
            }
            if (pushPrices && changed) // prices go with stock changes and with a full sync
            {
                if (await client.SetPriceAsync(c, item, i.SalePrice, ct) is { } perr) problems.Add($"{i.Sku} price: {perr}");
                else priceCount++;
            }
            if ((stock + priceCount) % 50 == 0) await db.SaveChangesAsync(ct);
        }
        await db.SaveChangesAsync(ct);
        return (stock, priceCount);
    }

    // ------------------------------------------------------------------ orders
    private async Task<(int Imported, int Failed)> ImportAsync(ResolvedConnection c, IShopClient client, List<string> problems, CancellationToken ct)
    {
        var storeId = c.GuidOf("StoreId") ?? throw new BadRequestException("Choose the store that fulfils online orders.");
        var registerId = c.GuidOf("RegisterId") ?? throw new BadRequestException("Choose the register for online sales.");
        var storeRow = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct) ?? throw new BadRequestException("The fulfilment store was not found.");
        if (!await db.Registers.AnyAsync(r => r.Id == registerId && r.StoreId == storeId, ct)) throw new BadRequestException("The online register must belong to the fulfilment store.");

        var since = c.Entity.SyncCursor ?? DateTime.UtcNow.AddDays(-1);
        var orders = await client.OrdersSinceAsync(c, since, ct);
        if (orders.Count == 0) return (0, 0);

        var cashier = await accounts.ForIntegrationAsync(client.Provider, ct);
        var externalIds = orders.Select(x => x.ExternalId).ToList();
        var known = (await db.ExternalOrders.Where(o => o.Provider == client.Provider && externalIds.Contains(o.ExternalId))
            .Select(o => o.ExternalId).ToListAsync(ct)).ToHashSet();
        var skus = orders.SelectMany(o => o.Lines).Select(l => l.Sku).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
        var variants = await db.ProductVariants.AsNoTracking().Where(v => skus.Contains(v.Sku))
            .Select(v => new { v.Id, v.ProductId, v.Sku, Name = v.Name == null ? v.Product.Name : v.Product.Name + " " + v.Name, v.CostPrice, v.Product.TrackStock,
                Tax = v.Product.TaxGroup != null ? v.Product.TaxGroup.RatePercent : 0 })
            .ToDictionaryAsync(v => v.Sku, StringComparer.OrdinalIgnoreCase, ct);

        int imported = 0, failed = 0;
        foreach (var o in orders.OrderBy(o => o.CreatedAt))
        {
            if (known.Contains(o.ExternalId)) continue;
            var missing = o.Lines.Where(l => l.Sku is null || !variants.ContainsKey(l.Sku)).Select(l => l.Sku ?? l.Name).ToList();
            var record = new ExternalOrder { Id = Guid.NewGuid(), Provider = client.Provider, ExternalId = o.ExternalId, ExternalNumber = o.Number, Total = o.Total, OrderedAt = o.CreatedAt, Status = "Imported" };
            if (missing.Count > 0 || o.Lines.Count == 0)
            {
                record.Status = "Failed";
                record.Error = missing.Count > 0 ? "Unknown SKUs: " + string.Join(", ", missing.Take(10)) : "Order has no lines.";
                db.ExternalOrders.Add(record);
                await db.SaveChangesAsync(ct);
                problems.Add($"Order {o.Number}: {record.Error}");
                failed++;
                continue;
            }

            var sale = await atomic.RunInTransactionAsync(async () =>
            {
                var s = new Sale
                {
                    Id = Guid.NewGuid(), StoreId = storeId, RegisterId = registerId, CashierId = cashier.Id, CashierName = cashier.FullName,
                    Status = SaleStatus.Completed, CompletedAt = o.CreatedAt, ClientNumber = $"{client.Provider}-{o.Number}",
                    Notes = $"Online order {o.Number} ({client.Provider})",
                    Number = await atomic.NextNumberAsync(me.TenantId!.Value, storeId, storeRow.Code, DocumentType.Sale, ct)
                };
                var lineNo = 0;
                foreach (var l in o.Lines)
                {
                    var v = variants[l.Sku!];
                    var net = Math.Round(l.UnitPrice * l.Quantity, 2);
                    var tax = v.Tax > 0 ? Math.Round(net * v.Tax / (100 + v.Tax), 2) : 0; // online prices include tax
                    s.Lines.Add(new SaleLine
                    {
                        SaleId = s.Id, LineNo = ++lineNo, ProductId = v.ProductId, VariantId = v.Id, Sku = v.Sku, Name = v.Name, Quantity = l.Quantity,
                        BasePrice = l.UnitPrice, UnitPrice = l.UnitPrice, TaxRate = v.Tax, TaxAmount = tax, NetTotal = net, UnitCost = v.CostPrice, TrackStock = v.TrackStock
                    });
                    if (v.TrackStock)
                    {
                        var balance = await atomic.AdjustStockAsync(me.TenantId!.Value, storeId, v.Id, -l.Quantity, ct);
                        db.StockMovements.Add(new StockMovement
                        {
                            StoreId = storeId, VariantId = v.Id, Type = StockMovementType.Sale, Quantity = -l.Quantity, UnitCost = v.CostPrice, BalanceAfter = balance,
                            ReferenceType = "Sale", ReferenceId = s.Id, ReferenceNumber = s.Number, Date = o.CreatedAt, Notes = $"Online order {o.Number}"
                        });
                    }
                }
                s.Subtotal = s.Lines.Sum(l => l.NetTotal);
                s.TaxTotal = s.Lines.Sum(l => l.TaxAmount);
                s.Total = s.PaidTotal = s.Subtotal;
                s.CostTotal = s.Lines.Sum(l => l.Quantity * l.UnitCost);
                s.Payments.Add(new SalePayment { SaleId = s.Id, Method = PaymentMethod.BankTransfer, Amount = s.Total, Tendered = s.Total, Reference = $"{client.Provider} {o.Number}", Date = o.CreatedAt });
                db.Sales.Add(s);
                record.SaleId = s.Id;
                db.ExternalOrders.Add(record);
                await db.SaveChangesAsync(ct);
                return s;
            }, ct);

            imported++;
            // Same follow-ups as a register sale: workflows, webhooks, FBR (if the store is set up for it).
            await workflows.TriggerSafelyAsync("Sale", WorkflowTrigger.Completed, sale.Id, sale.Number, new Dictionary<string, object?>
            {
                ["total"] = sale.Total, ["storeId"] = sale.StoreId, ["channel"] = "online", ["provider"] = client.Provider.ToString(), ["orderNumber"] = o.Number
            }, ct);
        }

        var connection = await db.IntegrationConnections.FirstAsync(x => x.Provider == client.Provider, ct);
        connection.SyncCursor = orders.Max(o => o.CreatedAt);
        await db.SaveChangesAsync(ct);
        log.LogInformation("{Provider}: imported {Imported} orders, {Failed} failed", client.Provider, imported, failed);
        return (imported, failed);
    }

    public async Task<IReadOnlyList<ExternalOrder>> OrdersAsync(IntegrationProvider? provider, bool failedOnly, int take, CancellationToken ct)
        => await db.ExternalOrders.AsNoTracking().Where(o => (provider == null || o.Provider == provider) && (!failedOnly || o.Status == "Failed"))
            .OrderByDescending(o => o.OrderedAt).Take(Math.Clamp(take, 1, 500)).ToListAsync(ct);

    /// <summary>Removes a failed import so the next sync tries the order again (after fixing SKUs).</summary>
    public async Task RetryOrderAsync(Guid id, CancellationToken ct)
    {
        var o = await db.ExternalOrders.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Online order", id);
        if (o.Status != "Failed") throw new BadRequestException("Only failed orders can be retried.");
        db.ExternalOrders.Remove(o);
        var c = await db.IntegrationConnections.FirstOrDefaultAsync(x => x.Provider == o.Provider, ct);
        if (c is not null && c.SyncCursor > o.OrderedAt) c.SyncCursor = o.OrderedAt.AddSeconds(-1);
        await db.SaveChangesAsync(ct);
    }
}
