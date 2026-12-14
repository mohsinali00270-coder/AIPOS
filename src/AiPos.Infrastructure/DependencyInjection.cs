using AiPos.Application.Interfaces;
using AiPos.Infrastructure.Ai;
using AiPos.Infrastructure.CustomFields;
using AiPos.Infrastructure.Forecasting;
using AiPos.Infrastructure.Integrations;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Inventory;
using AiPos.Infrastructure.Pos;
using AiPos.Infrastructure.Purchasing;
using AiPos.Infrastructure.Reporting;
using AiPos.Infrastructure.Workflows;
using AiPos.Infrastructure.Security;
using AiPos.Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AiPos.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.Configure<JwtSettings>(config.GetSection("Jwt"));

        services.AddDbContext<AppDbContext>(options =>
            options.UseSqlServer(
                config.GetConnectionString("Default"),
                sql => sql.EnableRetryOnFailure(3)));

        services.AddScoped<CurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<ITenantScope>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddSingleton<IPasswordHasher, PasswordHasherService>();
        services.AddSingleton<ITokenService, TokenService>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<IStoreAccess, StoreAccess>();
        services.AddScoped<IAuthService, AuthService>();

        // Phase 2
        services.AddScoped<ICustomFieldService, CustomFieldService>();
        services.AddScoped<CustomFieldAdminService>();
        services.AddScoped<IPricingService, PricingService>();
        services.AddScoped<IFileStorage, LocalFileStorage>();
        services.AddScoped<ProductService>();
        services.AddScoped<ProductImportExportService>();

        // Phase 3 — POS
        services.AddScoped<ApprovalService>();
        services.AddScoped<PosAtomic>();
        services.AddScoped<SaleService>();
        services.AddScoped<ReturnService>();
        services.AddScoped<ShiftService>();
        services.AddScoped<CustomerService>();
        services.AddScoped<ReceiptService>();
        services.AddScoped<SyncService>();

        // Phase 4 — inventory, purchasing, workflows
        services.AddScoped<InventoryService>();
        services.AddScoped<StockCountService>();
        services.AddScoped<PurchasingService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<WorkflowEngine>();
        services.AddScoped<WorkflowAdminService>();
        services.AddScoped<IWorkflowRecordHandler, PurchaseOrderWorkflowHandler>();
        services.AddScoped<IWorkflowRecordHandler, StockAdjustmentWorkflowHandler>();
        services.AddScoped<IWorkflowRecordHandler, StockCountWorkflowHandler>();
        services.AddHttpClient("workflows", c => c.Timeout = TimeSpan.FromSeconds(10));
        if (config.GetValue("Workflows:WorkerEnabled", true))
            services.AddHostedService<WorkflowWorker>();

        // ---- Phase 5: reports and AI
        // Data Protection encrypts tenant AI keys. Keys live in a folder (set DataProtection:KeysPath in production
        // and back it up — losing it means tenants must re-enter their AI keys).
        var dp = services.AddDataProtection().SetApplicationName("AiPos");
        if (config["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
            dp.PersistKeysToFileSystem(new DirectoryInfo(keysPath));

        services.AddScoped<ReportEngine>();
        services.AddScoped<StandardReports>();
        services.AddScoped<SavedReportService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<AiGateway>();
        services.AddScoped<IAiGateway>(sp => sp.GetRequiredService<AiGateway>());
        services.AddScoped<AiQueryService>();
        services.AddScoped<InsightsService>();
        services.AddHttpClient("ai", c => c.Timeout = TimeSpan.FromSeconds(config.GetValue("Ai:TimeoutSeconds", 45)));
        if (config.GetValue("Reporting:WorkerEnabled", true))
            services.AddHostedService<ReportingWorker>();

        // ---- Phase 6: forecasting and predictions
        services.AddScoped<ForecastRunner>();
        services.AddScoped<ForecastService>();
        if (config.GetValue("Forecasting:WorkerEnabled", true))
            services.AddHostedService<ForecastWorker>();

        // ---- Phase 7: integrations and launch
        services.AddHttpClient("integrations", c => c.Timeout = TimeSpan.FromSeconds(config.GetValue("Integrations:TimeoutSeconds", 20)));
        services.AddHttpClient("wallets", c => c.Timeout = TimeSpan.FromSeconds(75)); // customer approves on the phone
        services.AddScoped<IntegrationStore>();
        services.AddScoped<IntegrationHttp>();
        services.AddScoped<IntegrationEvents>();
        services.AddScoped<ServiceAccounts>();
        services.AddScoped<IntegrationAdminService>();
        services.AddScoped<FbrClient>();
        services.AddScoped<FiscalService>();
        services.AddScoped<WhatsAppSender>();
        services.AddScoped<SmsSender>();
        services.AddScoped<EmailSender>();
        services.AddScoped<MessageDispatcher>();
        services.AddScoped<CustomerMessaging>();
        services.AddScoped<WalletPaymentService>();
        services.AddScoped<IShopClient, WooCommerceClient>();
        services.AddScoped<IShopClient, ShopifyClient>();
        services.AddScoped<EcommerceService>();
        services.AddScoped<AccountingExportService>();
        services.AddScoped<PublicApiService>();
        services.AddScoped<OutboxProcessor>();
        services.AddScoped<AiWorkflowDrafter>();
        if (config.GetValue("Integrations:WorkerEnabled", true))
            services.AddHostedService<OutboxWorker>();

        return services;
    }
}
