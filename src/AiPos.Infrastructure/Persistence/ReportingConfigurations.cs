using AiPos.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AiPos.Infrastructure.Persistence;

public sealed class AiSettingsConfig : IEntityTypeConfiguration<AiSettings>
{
    public void Configure(EntityTypeBuilder<AiSettings> b)
    {
        b.ToTable("AiSettings");
        b.HasIndex(x => x.TenantId).IsUnique().HasFilter(Sql.NotDeleted);
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Model).HasMaxLength(100);
        b.Property(x => x.BaseUrl).HasMaxLength(300);
        b.Property(x => x.EncryptedApiKey).HasMaxLength(2000);
        b.Property(x => x.BriefingTime).HasMaxLength(5);
    }
}

public sealed class AiUsageLogConfig : IEntityTypeConfiguration<AiUsageLog>
{
    public void Configure(EntityTypeBuilder<AiUsageLog> b)
    {
        b.ToTable("AiUsageLogs");
        b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        b.Property(x => x.UserName).HasMaxLength(50);
        b.Property(x => x.Feature).HasMaxLength(30).IsRequired();
        b.Property(x => x.Provider).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Model).HasMaxLength(100);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.Property(x => x.PromptExcerpt).HasMaxLength(4000);
        b.Property(x => x.ResponseExcerpt).HasMaxLength(4000);
    }
}

public sealed class AiQueryLogConfig : IEntityTypeConfiguration<AiQueryLog>
{
    public void Configure(EntityTypeBuilder<AiQueryLog> b)
    {
        b.ToTable("AiQueryLogs");
        b.HasIndex(x => new { x.TenantId, x.UserId, x.CreatedAt });
        b.HasIndex(x => x.ConversationId);
        b.Property(x => x.UserName).HasMaxLength(50);
        b.Property(x => x.Question).HasMaxLength(500).IsRequired();
        b.Property(x => x.Language).HasMaxLength(10);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Title).HasMaxLength(200);
        b.Property(x => x.Clarification).HasMaxLength(500);
        b.Property(x => x.Summary).HasMaxLength(2000);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.Property(x => x.FeedbackComment).HasMaxLength(500);
    }
}

public sealed class SavedReportConfig : IEntityTypeConfiguration<SavedReport>
{
    public void Configure(EntityTypeBuilder<SavedReport> b)
    {
        b.ToTable("SavedReports");
        b.HasIndex(x => new { x.TenantId, x.OwnerUserId });
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.SpecJson).IsRequired();
        b.Property(x => x.ChartType).HasMaxLength(10);
        b.Property(x => x.Frequency).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.ScheduleTime).HasMaxLength(5);
        b.Property(x => x.ScheduleDay).HasConversion<string>().HasMaxLength(10);
    }
}

public sealed class InsightConfig : IEntityTypeConfiguration<Insight>
{
    public void Configure(EntityTypeBuilder<Insight> b)
    {
        b.ToTable("Insights");
        b.HasIndex(x => new { x.TenantId, x.Key }).IsUnique().HasFilter(Sql.NotDeleted);
        b.HasIndex(x => new { x.TenantId, x.Date, x.IsDismissed });
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Key).HasMaxLength(200).IsRequired();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Body).HasMaxLength(2000).IsRequired();
        b.Property(x => x.Entity).HasMaxLength(50);
        b.Property(x => x.Link).HasMaxLength(300);
    }
}
