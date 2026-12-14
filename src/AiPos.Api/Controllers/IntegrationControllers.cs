using AiPos.Api.Infrastructure;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Ai;
using AiPos.Infrastructure.Integrations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AiPos.Api.Controllers;

[ApiController]
[Route("api/integrations")]
public sealed class IntegrationsController(IntegrationAdminService admin, EcommerceService shops) : ControllerBase
{
    /// <summary>Every provider with its settings form (secret values are never returned, only whether they are set).</summary>
    [HttpGet, HasPermission("Integrations.View")]
    public Task<IReadOnlyList<IntegrationDto>> List(CancellationToken ct) => admin.ListAsync(ct);

    [HttpGet("{provider}"), HasPermission("Integrations.View")]
    public Task<IntegrationDto> Get(IntegrationProvider provider, CancellationToken ct) => admin.GetAsync(provider, ct);

    [HttpPut("{provider}"), HasPermission("Integrations.Edit")]
    public Task<IntegrationDto> Save(IntegrationProvider provider, SaveIntegrationRequest r, CancellationToken ct) => admin.SaveAsync(provider, r, ct);

    [HttpPost("{provider}/test"), HasPermission("Integrations.Edit")]
    public Task<TestIntegrationResultDto> Test(IntegrationProvider provider, TestIntegrationRequest r, CancellationToken ct) => admin.TestAsync(provider, r, ct);

    [HttpGet("logs"), HasPermission("Integrations.View")]
    public Task<IReadOnlyList<IntegrationLogDto>> Logs([FromQuery] string? provider, [FromQuery] bool failedOnly = false, [FromQuery] int take = 100,
        CancellationToken ct = default) => admin.LogsAsync(provider, failedOnly, take, ct);

    // ---- online shops
    /// <summary>Sync now. allItems=true re-sends stock (and prices, if enabled) for every linked item.</summary>
    [HttpPost("{provider}/sync"), HasPermission("Integrations.Edit")]
    public Task<ShopSyncResultDto> Sync(IntegrationProvider provider, [FromQuery] bool stock = true, [FromQuery] bool orders = true, [FromQuery] bool allItems = false,
        CancellationToken ct = default)
        => provider is IntegrationProvider.WooCommerce or IntegrationProvider.Shopify
            ? shops.SyncAsync(provider, stock, orders, allItems, ct)
            : throw new AiPos.Application.Common.BadRequestException("Only online shops can be synced.");

    [HttpGet("online-orders"), HasPermission("Sales.View")]
    public Task<IReadOnlyList<ExternalOrder>> OnlineOrders([FromQuery] IntegrationProvider? provider, [FromQuery] bool failedOnly = false, [FromQuery] int take = 100,
        CancellationToken ct = default) => shops.OrdersAsync(provider, failedOnly, take, ct);

    [HttpPost("online-orders/{id:guid}/retry"), HasPermission("Integrations.Edit")]
    public async Task<IActionResult> RetryOrder(Guid id, CancellationToken ct)
    {
        await shops.RetryOrderAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/fiscal")]
public sealed class FiscalController(FiscalService fiscal) : ControllerBase
{
    /// <summary>Register calls this right after completing a sale to get the FBR invoice number for the receipt (falls back to background retries).</summary>
    [HttpPost("sales/{saleId:guid}/post"), HasPermission("Sales.Create")]
    public async Task<ActionResult<FiscalResultDto>> PostSale(Guid saleId, CancellationToken ct)
        => await fiscal.PostSaleAsync(saleId, ct) is { } r ? r : NotFound(new { message = "FBR integration is not enabled." });

    [HttpGet("sales/{saleId:guid}"), HasPermission("Sales.View")]
    public async Task<ActionResult<FiscalResultDto>> ForSale(Guid saleId, CancellationToken ct)
        => await fiscal.ForSaleAsync(saleId, ct) is { } r ? r : NotFound();

    /// <summary>Sales and returns not yet accepted by FBR.</summary>
    [HttpGet("problems"), HasPermission("Integrations.View")]
    public Task<IReadOnlyList<FiscalResultDto>> Problems([FromQuery] int take = 100, CancellationToken ct = default) => fiscal.ProblemsAsync(take, ct);

    [HttpPost("retry"), HasPermission("Integrations.Edit")]
    public async Task<object> Retry(CancellationToken ct) => new { posted = await fiscal.RetryFailedAsync(ct) };
}

[ApiController]
[Route("api/wallet-payments")]
public sealed class WalletPaymentsController(WalletPaymentService wallets) : ControllerBase
{
    /// <summary>Starts a JazzCash / Easypaisa charge. Poll GET /{id}?refresh=true until Succeeded, then add a MobileWallet payment with Reference = TxnRef.</summary>
    [HttpPost, HasPermission("Sales.Create")]
    public Task<WalletPaymentDto> Start(StartWalletPaymentRequest r, CancellationToken ct) => wallets.StartAsync(r, ct);

    [HttpGet("{id:guid}"), HasPermission("Sales.Create")]
    public Task<WalletPaymentDto> Get(Guid id, [FromQuery] bool refresh = false, CancellationToken ct = default) => wallets.GetAsync(id, refresh, ct);
}

[ApiController]
[Route("api/messages")]
public sealed class CustomerMessagesController(CustomerMessaging messaging) : ControllerBase
{
    /// <summary>Digital receipt by WhatsApp, SMS or email.</summary>
    [HttpPost("receipts/{saleId:guid}"), HasPermission("Sales.Create")]
    public async Task<IActionResult> SendReceipt(Guid saleId, SendReceiptRequest r, CancellationToken ct)
    {
        await messaging.SendReceiptAsync(saleId, r, ct);
        return Accepted();
    }

    /// <summary>Udhaar reminders to every customer owing at least minBalance.</summary>
    [HttpPost("credit-reminders"), HasPermission("Customers.Edit")]
    public Task<CreditReminderResultDto> CreditReminders([FromQuery] decimal minBalance = 500, [FromQuery] NotificationChannel channel = NotificationChannel.WhatsApp,
        CancellationToken ct = default) => messaging.QueueCreditRemindersAsync(minBalance, channel, ct);
}

[ApiController]
[Route("api/accounting")]
public sealed class AccountingController(AccountingExportService export) : ControllerBase
{
    [HttpGet("accounts"), HasPermission("Reports.Export")]
    public IReadOnlyDictionary<string, string> DefaultAccounts() => AccountingExportService.DefaultAccounts;

    /// <summary>Daily journals as QuickBooks CSV, Xero manual-journal CSV or Excel.</summary>
    [HttpPost("export"), HasPermission("Reports.Export")]
    public async Task<IActionResult> Export(AccountingExportRequest r, CancellationToken ct)
    {
        var (content, type, name) = await export.ExportAsync(r, ct);
        return File(content, type, name);
    }

    [HttpPost("preview"), HasPermission("Reports.Export")]
    public Task<IReadOnlyList<JournalLine>> Preview(AccountingExportRequest r, CancellationToken ct) => export.JournalsAsync(r, ct);
}

[ApiController]
[Route("api/developer")]
public sealed class DeveloperController(PublicApiService api) : ControllerBase
{
    [HttpGet("events")]
    [HasPermission("Integrations.View")]
    public IReadOnlyCollection<string> Events() => IntegrationEvents.EventNames;

    [HttpGet("webhooks"), HasPermission("Integrations.View")]
    public Task<IReadOnlyList<WebhookDto>> Webhooks(CancellationToken ct) => api.WebhooksAsync(ct);

    /// <summary>The signing secret is returned only here, once.</summary>
    [HttpPost("webhooks"), HasPermission("Integrations.Create")]
    public Task<WebhookCreatedDto> CreateWebhook(SaveWebhookRequest r, CancellationToken ct) => api.CreateWebhookAsync(r, ct);

    [HttpPut("webhooks/{id:guid}"), HasPermission("Integrations.Edit")]
    public Task<WebhookDto> UpdateWebhook(Guid id, SaveWebhookRequest r, CancellationToken ct) => api.UpdateWebhookAsync(id, r, ct);

    [HttpDelete("webhooks/{id:guid}"), HasPermission("Integrations.Delete")]
    public async Task<IActionResult> DeleteWebhook(Guid id, CancellationToken ct)
    {
        await api.DeleteWebhookAsync(id, ct);
        return NoContent();
    }

    [HttpPost("webhooks/{id:guid}/ping"), HasPermission("Integrations.Edit")]
    public async Task<IActionResult> Ping(Guid id, CancellationToken ct)
    {
        await api.PingAsync(id, ct);
        return Accepted();
    }

    [HttpGet("webhooks/{id:guid}/deliveries"), HasPermission("Integrations.View")]
    public Task<IReadOnlyList<WebhookDeliveryDto>> Deliveries(Guid id, [FromQuery] int take = 50, CancellationToken ct = default) => api.DeliveriesAsync(id, take, ct);

    [HttpGet("api-keys"), HasPermission("Integrations.View")]
    public Task<IReadOnlyList<ApiKeyDto>> ApiKeys(CancellationToken ct) => api.ApiKeysAsync(ct);

    /// <summary>The full key is returned only here, once. It acts with the chosen role, limited to the chosen stores.</summary>
    [HttpPost("api-keys"), HasPermission("Integrations.Create")]
    public Task<ApiKeyCreatedDto> CreateApiKey(CreateApiKeyRequest r, CancellationToken ct) => api.CreateApiKeyAsync(r, ct);

    [HttpDelete("api-keys/{id:guid}"), HasPermission("Integrations.Delete")]
    public async Task<IActionResult> RevokeApiKey(Guid id, CancellationToken ct)
    {
        await api.RevokeApiKeyAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/ai")]
public sealed class AiWorkflowController(AiWorkflowDrafter drafter) : ControllerBase
{
    /// <summary>Describe a workflow in plain words; get a validated draft (save=true stores it inactive for review and publishing).</summary>
    [HttpPost("workflow-draft"), HasPermission("Workflows.Create"), EnableRateLimiting("ai")]
    public Task<WorkflowDraftDto> Draft(WorkflowDraftRequest r, CancellationToken ct) => drafter.DraftAsync(r, ct);
}
