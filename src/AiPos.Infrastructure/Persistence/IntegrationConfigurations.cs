using AiPos.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AiPos.Infrastructure.Persistence;

public sealed class IntegrationConnectionConfig : IEntityTypeConfiguration<IntegrationConnection>
{
    public void Configure(EntityTypeBuilder<IntegrationConnection> b)
    {
        b.ToTable("IntegrationConnections");
        b.HasIndex(x => new { x.TenantId, x.Provider }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.SettingsJson).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(1000);
    }
}

public sealed class IntegrationLogConfig : IEntityTypeConfiguration<IntegrationLog>
{
    public void Configure(EntityTypeBuilder<IntegrationLog> b)
    {
        b.ToTable("IntegrationLogs");
        b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        b.HasIndex(x => new { x.TenantId, x.RecordId });
        b.Property(x => x.Provider).HasMaxLength(20).IsRequired();
        b.Property(x => x.Operation).HasMaxLength(50).IsRequired();
        b.Property(x => x.RecordNumber).HasMaxLength(50);
        b.Property(x => x.Request).HasMaxLength(4000);
        b.Property(x => x.Response).HasMaxLength(4000);
        b.Property(x => x.Error).HasMaxLength(1000);
    }
}

public sealed class OutboxMessageConfig : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("OutboxMessages");
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasIndex(x => new { x.TenantId, x.RecordId });
        b.Property(x => x.Type).HasMaxLength(20).IsRequired();
        b.Property(x => x.EventName).HasMaxLength(50);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LastError).HasMaxLength(1000);
    }
}

public sealed class WebhookSubscriptionConfig : IEntityTypeConfiguration<WebhookSubscription>
{
    public void Configure(EntityTypeBuilder<WebhookSubscription> b)
    {
        b.ToTable("WebhookSubscriptions");
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Url).HasMaxLength(500).IsRequired();
        b.Property(x => x.EncryptedSecret).IsRequired();
        b.Property(x => x.EventsJson).HasMaxLength(1000).IsRequired();
    }
}

public sealed class ApiKeyConfig : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> b)
    {
        b.ToTable("ApiKeys");
        b.HasIndex(x => x.KeyHash).IsUnique();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Prefix).HasMaxLength(20).IsRequired();
        b.Property(x => x.KeyHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.CreatedByName).HasMaxLength(100).IsRequired();
        b.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ServiceUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class FiscalInvoiceConfig : IEntityTypeConfiguration<FiscalInvoice>
{
    public void Configure(EntityTypeBuilder<FiscalInvoice> b)
    {
        b.ToTable("FiscalInvoices");
        b.HasIndex(x => new { x.TenantId, x.Usin }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.SaleId });
        b.HasIndex(x => new { x.TenantId, x.ReturnId });
        b.HasIndex(x => new { x.TenantId, x.Status });
        b.Property(x => x.Usin).HasMaxLength(50).IsRequired();
        b.Property(x => x.RefUsin).HasMaxLength(50);
        b.Property(x => x.FbrInvoiceNumber).HasMaxLength(100);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.TotalBillAmount).HasPrecision(18, 2);
        b.Property(x => x.LastError).HasMaxLength(1000);
    }
}

public sealed class WalletPaymentConfig : IEntityTypeConfiguration<WalletPayment>
{
    public void Configure(EntityTypeBuilder<WalletPayment> b)
    {
        b.ToTable("WalletPayments");
        b.HasIndex(x => new { x.TenantId, x.TxnRef }).IsUnique();
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.MobileNumber).HasMaxLength(20).IsRequired();
        b.Property(x => x.TxnRef).HasMaxLength(40).IsRequired();
        b.Property(x => x.ProviderCode).HasMaxLength(20);
        b.Property(x => x.ProviderMessage).HasMaxLength(500);
        b.Property(x => x.ProviderTxnId).HasMaxLength(100);
        b.Property(x => x.CreatedByName).HasMaxLength(100).IsRequired();
    }
}

public sealed class ExternalOrderConfig : IEntityTypeConfiguration<ExternalOrder>
{
    public void Configure(EntityTypeBuilder<ExternalOrder> b)
    {
        b.ToTable("ExternalOrders");
        b.HasIndex(x => new { x.TenantId, x.Provider, x.ExternalId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ExternalId).HasMaxLength(100).IsRequired();
        b.Property(x => x.ExternalNumber).HasMaxLength(50);
        b.Property(x => x.Status).HasMaxLength(20).IsRequired();
        b.Property(x => x.Total).HasPrecision(18, 2);
        b.Property(x => x.Error).HasMaxLength(1000);
    }
}

public sealed class ExternalProductLinkConfig : IEntityTypeConfiguration<ExternalProductLink>
{
    public void Configure(EntityTypeBuilder<ExternalProductLink> b)
    {
        b.ToTable("ExternalProductLinks");
        b.HasIndex(x => new { x.TenantId, x.Provider, x.VariantId }).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ExternalProductId).HasMaxLength(100).IsRequired();
        b.Property(x => x.ExternalVariantId).HasMaxLength(100);
        b.Property(x => x.ExternalInventoryItemId).HasMaxLength(100);
        b.Property(x => x.LastPushedQuantity).HasPrecision(18, 3);
    }
}
