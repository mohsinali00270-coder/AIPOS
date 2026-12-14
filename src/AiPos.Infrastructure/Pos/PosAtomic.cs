using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiPos.Infrastructure.Pos;

/// <summary>
/// Single-statement SQL updates for counters that many registers change at once (stock, customer balances,
/// loyalty points, coupon usage, document numbers). Call inside <see cref="RunInTransactionAsync"/> so they
/// commit or roll back together with the sale.
/// </summary>
public sealed class PosAtomic(AppDbContext db)
{
    /// <summary>Runs the work in a transaction, retried as a whole on transient SQL errors.</summary>
    public Task<T> RunInTransactionAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        // Entities added by a failed attempt are detached before a retry, so nothing is inserted twice.
        var before = db.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        var attempt = 0;
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            if (attempt++ > 0)
                foreach (var entry in db.ChangeTracker.Entries().Where(e => !before.Contains(e.Entity)).ToList())
                    entry.State = Microsoft.EntityFrameworkCore.EntityState.Detached;

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var result = await work();
            await tx.CommitAsync(ct);
            return result;
        });
    }

    /// <summary>Next number for a store and document type, e.g. 123 → "MAIN-S-000123".</summary>
    public async Task<string> NextNumberAsync(Guid tenantId, Guid storeId, string storeCode, DocumentType type, CancellationToken ct)
    {
        var typeText = type.ToString();
        await db.Database.ExecuteSqlRawAsync(
            "IF NOT EXISTS (SELECT 1 FROM DocumentSequences WITH (UPDLOCK, HOLDLOCK) WHERE StoreId = {0} AND DocumentType = {1}) " +
            "INSERT INTO DocumentSequences (TenantId, StoreId, DocumentType, NextNumber) VALUES ({2}, {0}, {1}, 1);",
            [storeId, typeText, tenantId], ct);

        var next = (await db.Database.SqlQueryRaw<long>(
            "UPDATE DocumentSequences SET NextNumber = NextNumber + 1 OUTPUT deleted.NextNumber AS [Value] " +
            "WHERE StoreId = {0} AND DocumentType = {1}", storeId, typeText).ToListAsync(ct)).Single();

        var prefix = type switch
        {
            DocumentType.Sale => "S",
            DocumentType.Return => "R",
            DocumentType.PurchaseOrder => "PO",
            DocumentType.GoodsReceipt => "GRN",
            DocumentType.PurchaseReturn => "PR",
            DocumentType.Transfer => "TR",
            DocumentType.StockCount => "SC",
            DocumentType.Adjustment => "ADJ",
            _ => "DOC"
        };
        return $"{storeCode}-{prefix}-{next:D6}";
    }

    // ------------------------------------------------------------------ Phase 4: batches, suppliers, reorder levels
    /// <summary>Adds quantity to a batch (creates it if missing).</summary>
    public Task AddToBatchAsync(Guid tenantId, Guid storeId, Guid variantId, string batchNo, DateOnly? expiry, decimal qty, decimal unitCost,
        string sourceType, Guid sourceId, CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync(
            "MERGE StockBatches WITH (HOLDLOCK) AS t " +
            "USING (SELECT {1} AS StoreId, {2} AS VariantId, {3} AS BatchNo) AS s " +
            "ON t.StoreId = s.StoreId AND t.VariantId = s.VariantId AND t.BatchNo = s.BatchNo AND t.IsDeleted = 0 " +
            "WHEN MATCHED THEN UPDATE SET Quantity = t.Quantity + {0}, UpdatedAt = SYSUTCDATETIME() " +
            "WHEN NOT MATCHED THEN INSERT (Id, TenantId, StoreId, VariantId, BatchNo, ExpiryDate, Quantity, UnitCost, ReceivedAt, SourceType, SourceId, CreatedAt, IsDeleted) " +
            "VALUES ({4}, {5}, s.StoreId, s.VariantId, s.BatchNo, {6}, {0}, {7}, SYSUTCDATETIME(), {8}, {9}, SYSUTCDATETIME(), 0);",
            [qty, storeId, variantId, batchNo, Guid.NewGuid(), tenantId, (object?)expiry?.ToDateTime(TimeOnly.MinValue) ?? DBNull.Value, unitCost, sourceType, sourceId], ct);

    /// <summary>Takes quantity out of batches, earliest expiry first (FEFO). Batches never go below zero.</summary>
    public Task ConsumeFefoAsync(Guid storeId, Guid variantId, decimal qty, CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync(
            "DECLARE @remaining decimal(18,3) = {0}; DECLARE @id uniqueidentifier, @q decimal(18,3); " +
            "WHILE @remaining > 0 BEGIN " +
            "  SET @id = NULL; " +
            "  SELECT TOP 1 @id = Id, @q = Quantity FROM StockBatches WITH (UPDLOCK, ROWLOCK) " +
            "  WHERE StoreId = {1} AND VariantId = {2} AND IsDeleted = 0 AND Quantity > 0 " +
            "  ORDER BY CASE WHEN ExpiryDate IS NULL THEN 1 ELSE 0 END, ExpiryDate, ReceivedAt; " +
            "  IF @id IS NULL BREAK; " +
            "  IF @q >= @remaining BEGIN UPDATE StockBatches SET Quantity = Quantity - @remaining, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id; SET @remaining = 0; END " +
            "  ELSE BEGIN UPDATE StockBatches SET Quantity = 0, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id; SET @remaining = @remaining - @q; END " +
            "END",
            [qty, storeId, variantId], ct);

    /// <summary>Takes quantity from one named batch. Returns false if the batch does not have enough.</summary>
    public async Task<bool> ConsumeBatchAsync(Guid storeId, Guid variantId, string batchNo, decimal qty, CancellationToken ct)
        => await db.Database.ExecuteSqlRawAsync(
            "UPDATE StockBatches SET Quantity = Quantity - {0}, UpdatedAt = SYSUTCDATETIME() " +
            "WHERE StoreId = {1} AND VariantId = {2} AND BatchNo = {3} AND IsDeleted = 0 AND Quantity >= {0}",
            [qty, storeId, variantId, batchNo], ct) == 1;

    public async Task<decimal> AdjustSupplierBalanceAsync(Guid supplierId, decimal delta, CancellationToken ct)
        => (await db.Database.SqlQueryRaw<decimal>(
            "UPDATE Suppliers SET Balance = Balance + {0}, UpdatedAt = SYSUTCDATETIME() OUTPUT inserted.Balance AS [Value] WHERE Id = {1}",
            delta, supplierId).ToListAsync(ct)).Single();

    public Task SetReorderAsync(Guid tenantId, Guid storeId, Guid variantId, decimal level, decimal qty, CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync(
            "MERGE StockLevels WITH (HOLDLOCK) AS t " +
            "USING (SELECT {0} AS StoreId, {1} AS VariantId) AS s " +
            "ON t.StoreId = s.StoreId AND t.VariantId = s.VariantId AND t.IsDeleted = 0 " +
            "WHEN MATCHED THEN UPDATE SET ReorderLevel = {2}, ReorderQuantity = {3}, UpdatedAt = SYSUTCDATETIME() " +
            "WHEN NOT MATCHED THEN INSERT (Id, TenantId, StoreId, VariantId, Quantity, ReorderLevel, ReorderQuantity, CreatedAt, IsDeleted) " +
            "VALUES ({4}, {5}, s.StoreId, s.VariantId, 0, {2}, {3}, SYSUTCDATETIME(), 0);",
            [storeId, variantId, level, qty, Guid.NewGuid(), tenantId], ct);

    /// <summary>Adds delta to stock on hand (creates the row if missing) and returns the new quantity.</summary>
    public async Task<decimal> AdjustStockAsync(Guid tenantId, Guid storeId, Guid variantId, decimal delta, CancellationToken ct)
    {
        var rows = await db.Database.SqlQueryRaw<decimal>(
            "MERGE StockLevels WITH (HOLDLOCK) AS t " +
            "USING (SELECT {1} AS StoreId, {2} AS VariantId) AS s " +
            "ON t.StoreId = s.StoreId AND t.VariantId = s.VariantId AND t.IsDeleted = 0 " +
            "WHEN MATCHED THEN UPDATE SET Quantity = t.Quantity + {0}, UpdatedAt = SYSUTCDATETIME() " +
            "WHEN NOT MATCHED THEN INSERT (Id, TenantId, StoreId, VariantId, Quantity, CreatedAt, IsDeleted) " +
            "VALUES ({3}, {4}, s.StoreId, s.VariantId, {0}, SYSUTCDATETIME(), 0) " +
            "OUTPUT inserted.Quantity AS [Value];",
            delta, storeId, variantId, Guid.NewGuid(), tenantId).ToListAsync(ct);
        return rows.Single();
    }

    public Task<decimal> AdjustCustomerBalanceAsync(Guid customerId, decimal delta, CancellationToken ct)
        => AdjustCustomerAsync(customerId, "Balance", delta, ct);

    public Task<decimal> AdjustStoreCreditAsync(Guid customerId, decimal delta, CancellationToken ct)
        => AdjustCustomerAsync(customerId, "StoreCredit", delta, ct);

    public Task<decimal> AdjustLoyaltyPointsAsync(Guid customerId, decimal delta, CancellationToken ct)
        => AdjustCustomerAsync(customerId, "LoyaltyPoints", delta, ct);

    private async Task<decimal> AdjustCustomerAsync(Guid customerId, string column, decimal delta, CancellationToken ct)
    {
        // column is one of three constants above, never user input.
        var rows = await db.Database.SqlQueryRaw<decimal>(
            $"UPDATE Customers SET [{column}] = [{column}] + {{0}}, UpdatedAt = SYSUTCDATETIME() " +
            $"OUTPUT inserted.[{column}] AS [Value] WHERE Id = {{1}}", delta, customerId).ToListAsync(ct);
        return rows.Single();
    }

    public Task TouchCustomerAsync(Guid customerId, DateTime at, CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync(
            "UPDATE Customers SET LastPurchaseAt = {0} WHERE Id = {1} AND (LastPurchaseAt IS NULL OR LastPurchaseAt < {0})",
            [at, customerId], ct);

    /// <summary>Counts one use of a coupon. Returns false if its usage limit is reached.</summary>
    public async Task<bool> UseCouponAsync(Guid couponId, CancellationToken ct)
        => await db.Database.ExecuteSqlRawAsync(
            "UPDATE Coupons SET UsedCount = UsedCount + 1 WHERE Id = {0} AND (UsageLimit IS NULL OR UsedCount < UsageLimit)",
            [couponId], ct) == 1;

    public Task ReleaseCouponAsync(Guid couponId, CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync("UPDATE Coupons SET UsedCount = UsedCount - 1 WHERE Id = {0} AND UsedCount > 0", [couponId], ct);

    /// <summary>Changes stock and records the movement row (saved with the caller's SaveChanges).</summary>
    public async Task<decimal> MoveStockAsync(Guid tenantId, Guid storeId, Guid variantId, decimal delta, StockMovementType type,
        decimal unitCost, string refType, Guid refId, string? refNumber, string? notes, CancellationToken ct)
    {
        var balance = await AdjustStockAsync(tenantId, storeId, variantId, delta, ct);
        db.StockMovements.Add(new StockMovement
        {
            TenantId = tenantId, StoreId = storeId, VariantId = variantId, Type = type, Quantity = delta,
            UnitCost = unitCost, BalanceAfter = balance, ReferenceType = refType, ReferenceId = refId,
            ReferenceNumber = refNumber, Date = DateTime.UtcNow, Notes = notes
        });
        return balance;
    }
}
