using System.Reflection;
using System.Text.Json;
using AiPos.Application.Interfaces;
using AiPos.Domain.Common;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace AiPos.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser) : DbContext(options)
{
    private static readonly HashSet<string> NotAudited =
    [
        nameof(AppUser.PasswordHash), nameof(AppUser.PinHash), nameof(BaseEntity.RowVersion),
        nameof(BaseEntity.CreatedAt), nameof(BaseEntity.CreatedBy), nameof(BaseEntity.UpdatedAt),
        nameof(BaseEntity.UpdatedBy), nameof(AppUser.LastLoginAt), nameof(AppUser.FailedLoginCount),
        nameof(AppUser.LockoutEnd), nameof(Register.LastSeenAt),
        // Running balances: their history lives in the ledger / loyalty / stock tables.
        nameof(Customer.Balance), nameof(Customer.StoreCredit), nameof(Customer.LoyaltyPoints), nameof(Customer.LastPurchaseAt),
        nameof(Coupon.UsedCount), nameof(Sale.PrintCount), nameof(Supplier.Balance),
        nameof(StockLevel.LastLowStockAlertAt), nameof(WorkflowDefinition.LastScheduledRunAt),
        nameof(AiSettings.EncryptedApiKey), nameof(AiSettings.LastBriefingAt), nameof(AiSettings.LastInsightsRunAt), nameof(SavedReport.LastRunAt),
        nameof(ForecastSettings.LastRunAt),
        nameof(IntegrationConnection.EncryptedSecrets),
        nameof(WebhookSubscription.EncryptedSecret),
        nameof(ApiKey.KeyHash),
        nameof(ApiKey.LastUsedAt),
        nameof(IntegrationConnection.SyncCursor)
    ];

    /// <summary>High-volume rows that are themselves a history; not copied into AuditLogs.</summary>
    private static bool SkipAudit(BaseEntity e) => e is RefreshToken or SaleLine or SalePayment or SaleReturnLine
        or StockLevel or StockMovement or CustomerLedgerEntry or LoyaltyTransaction
        or StockBatch or StockAdjustmentLine or StockTransferLine or StockCountLine or SupplierLedgerEntry
        or PurchaseOrderLine or GoodsReceiptLine or PurchaseReturnLine
        or WorkflowInstance or WorkflowStepLog or Notification
        or AiUsageLog or AiQueryLog or Insight
        or ItemForecast or ReorderSuggestion or ForecastRun
        or IntegrationLog or OutboxMessage or FiscalInvoice or ExternalProductLink;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<Register> Registers => Set<Register>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserStore> UserStores => Set<UserStore>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    // Phase 2 — catalog
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<TaxGroup> TaxGroups => Set<TaxGroup>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<ProductBarcode> ProductBarcodes => Set<ProductBarcode>();
    public DbSet<ProductUnitConversion> ProductUnitConversions => Set<ProductUnitConversion>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<PriceListItem> PriceListItems => Set<PriceListItem>();

    // Phase 2 — dynamic fields
    public DbSet<FieldDefinition> FieldDefinitions => Set<FieldDefinition>();
    public DbSet<FieldPermission> FieldPermissions => Set<FieldPermission>();
    public DbSet<GridView> GridViews => Set<GridView>();

    // Phase 3 — POS
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerLedgerEntry> CustomerLedger => Set<CustomerLedgerEntry>();
    public DbSet<LoyaltyProgram> LoyaltyPrograms => Set<LoyaltyProgram>();
    public DbSet<LoyaltyTransaction> LoyaltyTransactions => Set<LoyaltyTransaction>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();
    public DbSet<SalePayment> SalePayments => Set<SalePayment>();
    public DbSet<SaleReturn> SaleReturns => Set<SaleReturn>();
    public DbSet<SaleReturnLine> SaleReturnLines => Set<SaleReturnLine>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<StockLevel> StockLevels => Set<StockLevel>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();

    // Phase 4 — inventory, purchasing, workflows
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockAdjustmentLine> StockAdjustmentLines => Set<StockAdjustmentLine>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockTransferLine> StockTransferLines => Set<StockTransferLine>();
    public DbSet<StockCount> StockCounts => Set<StockCount>();
    public DbSet<StockCountLine> StockCountLines => Set<StockCountLine>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<SupplierLedgerEntry> SupplierLedger => Set<SupplierLedgerEntry>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GoodsReceiptLine> GoodsReceiptLines => Set<GoodsReceiptLine>();
    public DbSet<PurchaseReturn> PurchaseReturns => Set<PurchaseReturn>();
    public DbSet<PurchaseReturnLine> PurchaseReturnLines => Set<PurchaseReturnLine>();
    public DbSet<WorkflowDefinition> WorkflowDefinitions => Set<WorkflowDefinition>();
    public DbSet<WorkflowVersion> WorkflowVersions => Set<WorkflowVersion>();
    public DbSet<WorkflowInstance> WorkflowInstances => Set<WorkflowInstance>();
    public DbSet<WorkflowStepLog> WorkflowStepLogs => Set<WorkflowStepLog>();
    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
    public DbSet<Notification> Notifications => Set<Notification>();

    // Phase 5 — reporting and AI
    public DbSet<AiSettings> TenantAiSettings => Set<AiSettings>();
    public DbSet<AiUsageLog> AiUsageLogs => Set<AiUsageLog>();
    public DbSet<AiQueryLog> AiQueryLogs => Set<AiQueryLog>();
    public DbSet<SavedReport> SavedReports => Set<SavedReport>();
    public DbSet<Insight> Insights => Set<Insight>();

    // Phase 6 — forecasting and predictions
    public DbSet<ForecastSettings> TenantForecastSettings => Set<ForecastSettings>();
    public DbSet<ForecastEvent> ForecastEvents => Set<ForecastEvent>();
    public DbSet<ProductSupplier> ProductSuppliers => Set<ProductSupplier>();
    public DbSet<ItemForecast> ItemForecasts => Set<ItemForecast>();
    public DbSet<ReorderSuggestion> ReorderSuggestions => Set<ReorderSuggestion>();
    public DbSet<ForecastRun> ForecastRuns => Set<ForecastRun>();

    // Phase 7 — integrations and launch
    public DbSet<IntegrationConnection> IntegrationConnections => Set<IntegrationConnection>();
    public DbSet<IntegrationLog> IntegrationLogs => Set<IntegrationLog>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<FiscalInvoice> FiscalInvoices => Set<FiscalInvoice>();
    public DbSet<WalletPayment> WalletPayments => Set<WalletPayment>();
    public DbSet<ExternalOrder> ExternalOrders => Set<ExternalOrder>();
    public DbSet<ExternalProductLink> ExternalProductLinks => Set<ExternalProductLink>();

    /// <summary>Tenant of the signed-in user; Guid.Empty when anonymous (then tenant data is hidden).</summary>
    public Guid CurrentTenantId => currentUser.TenantId ?? Guid.Empty;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        modelBuilder.HasDbFunction(typeof(SqlFunctions).GetMethod(nameof(SqlFunctions.JsonValue))!)
            .HasName("JSON_VALUE").IsBuiltIn();
        modelBuilder.HasDbFunction(typeof(SqlFunctions).GetMethod(nameof(SqlFunctions.JsonQuery))!)
            .HasName("JSON_QUERY").IsBuiltIn();

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            if (typeof(BaseEntity).IsAssignableFrom(entityType.ClrType))
            {
                modelBuilder.Entity(entityType.ClrType).Property(nameof(BaseEntity.RowVersion)).IsRowVersion();
                // Ids are created in code (Guid.NewGuid), so new child entities reached through navigations are inserted, not updated.
                modelBuilder.Entity(entityType.ClrType).Property(nameof(BaseEntity.Id)).ValueGeneratedNever();
            }
        }

        modelBuilder.Entity<Tenant>().HasQueryFilter(t => !t.IsDeleted);

        var applyFilter = typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            if (typeof(TenantEntity).IsAssignableFrom(entityType.ClrType) && entityType.BaseType is null)
                applyFilter.MakeGenericMethod(entityType.ClrType).Invoke(this, [modelBuilder]);
        }
    }

    private void ApplyTenantFilter<T>(ModelBuilder modelBuilder) where T : TenantEntity
        => modelBuilder.Entity<T>().HasQueryFilter(e => e.TenantId == CurrentTenantId && !e.IsDeleted);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampAndAudit();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampAndAudit();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Sets audit stamps and tenant id, turns deletes into soft deletes, and writes AuditLog rows.</summary>
    private void StampAndAudit()
    {
        var now = DateTime.UtcNow;
        var userId = currentUser.UserId;
        var audits = new List<AuditLog>();

        foreach (var entry in ChangeTracker.Entries<BaseEntity>().ToList())
        {
            AuditAction? action = null;

            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.CreatedBy ??= userId;
                    if (entry.Entity is TenantEntity te && te.TenantId == Guid.Empty)
                    {
                        if (CurrentTenantId == Guid.Empty)
                            throw new InvalidOperationException($"Cannot save {entry.Metadata.ClrType.Name} without a tenant.");
                        te.TenantId = CurrentTenantId;
                    }
                    action = AuditAction.Create;
                    break;

                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = userId;
                    var softDeleted = entry.Property(nameof(BaseEntity.IsDeleted));
                    action = (bool)softDeleted.CurrentValue! && !(bool)softDeleted.OriginalValue!
                        ? AuditAction.Delete
                        : AuditAction.Update;
                    break;

                case EntityState.Deleted:
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = userId;
                    action = AuditAction.Delete;
                    break;
            }

            if (action is null || SkipAudit(entry.Entity)) continue;

            var audit = BuildAudit(entry, action.Value, now);
            if (audit is not null) audits.Add(audit);
        }

        if (audits.Count > 0) AuditLogs.AddRange(audits);
    }

    private AuditLog? BuildAudit(EntityEntry<BaseEntity> entry, AuditAction action, DateTime now)
    {
        var oldValues = new Dictionary<string, object?>();
        var newValues = new Dictionary<string, object?>();

        foreach (var prop in entry.Properties)
        {
            var name = prop.Metadata.Name;
            if (NotAudited.Contains(name)) continue;

            if (action == AuditAction.Create)
            {
                newValues[name] = prop.CurrentValue;
            }
            else if (prop.IsModified && !Equals(prop.OriginalValue, prop.CurrentValue))
            {
                oldValues[name] = prop.OriginalValue;
                newValues[name] = prop.CurrentValue;
            }
        }

        if (action == AuditAction.Update && newValues.Count == 0) return null;

        var tenantId = entry.Entity switch
        {
            TenantEntity t => t.TenantId,
            Tenant t => t.Id,
            _ => CurrentTenantId
        };

        return new AuditLog
        {
            TenantId = tenantId,
            UserId = currentUser.UserId,
            UserName = currentUser.UserName,
            Action = action,
            EntityName = entry.Metadata.ClrType.Name,
            EntityId = entry.Entity.Id.ToString(),
            OldValues = oldValues.Count == 0 ? null : JsonSerializer.Serialize(oldValues),
            NewValues = newValues.Count == 0 ? null : JsonSerializer.Serialize(newValues),
            IpAddress = currentUser.IpAddress,
            Timestamp = now
        };
    }
}
