namespace AiPos.Domain.Common;

/// <summary>Base for every persisted business record: GUID key, audit stamps, soft delete, optimistic concurrency.</summary>
public abstract class BaseEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

public interface ITenantEntity
{
    Guid TenantId { get; set; }
}

/// <summary>Any record owned by one tenant. Filtered automatically by the current tenant.</summary>
public abstract class TenantEntity : BaseEntity, ITenantEntity
{
    public Guid TenantId { get; set; }

    /// <summary>JSON values for admin-defined dynamic columns (engine arrives in Phase 2).</summary>
    public string? CustomFields { get; set; }
}
