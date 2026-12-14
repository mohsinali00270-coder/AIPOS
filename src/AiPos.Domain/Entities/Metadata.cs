using AiPos.Domain.Common;
using AiPos.Domain.Enums;

namespace AiPos.Domain.Entities;

/// <summary>Definition of an admin-created dynamic column (DYN-01).</summary>
public class FieldDefinition : TenantEntity
{
    public CustomFieldEntity Entity { get; set; }

    /// <summary>Internal key used in JSON and APIs, e.g. "expiry_date". Immutable after create.</summary>
    public string Key { get; set; } = default!;
    public string Label { get; set; } = default!;
    public string? LabelUrdu { get; set; }
    public FieldType Type { get; set; }
    public bool IsRequired { get; set; }
    public string? DefaultValue { get; set; }

    // Validation
    public int? MaxLength { get; set; }
    public string? MinValue { get; set; }
    public string? MaxValue { get; set; }
    public int? Decimals { get; set; }
    public string? RegexPattern { get; set; }
    public string? RegexMessage { get; set; }

    /// <summary>JSON array of options for Dropdown / MultiSelect.</summary>
    public string? OptionsJson { get; set; }

    /// <summary>Target entity for Lookup fields (Category, Brand, Store, Unit, Product).</summary>
    public string? LookupEntity { get; set; }

    /// <summary>Formula for Calculated fields, e.g. ({salePrice} - {costPrice}) / {salePrice} * 100.</summary>
    public string? Formula { get; set; }

    public string? AllowedFileTypes { get; set; }
    public int? MaxFileSizeKb { get; set; }

    // Display
    public string? HelpText { get; set; }
    public string? GroupName { get; set; }
    public int DisplayOrder { get; set; }

    // Placement (DYN-04)
    public bool ShowOnPos { get; set; }
    public bool ShowOnReceipt { get; set; }
    public bool ShowInGrid { get; set; } = true;
    public bool IsFilterable { get; set; } = true;
    public bool IsSearchable { get; set; }
    public bool IncludeInImport { get; set; } = true;

    // Data rules (DYN-05/06)
    public bool IsUnique { get; set; }
    public bool IsIndexed { get; set; }
    public bool IsRetired { get; set; }

    /// <summary>Show the field only when a condition holds (DYN-02). JSON: {"field":"categoryId","op":"eq","value":"..."}.</summary>
    public string? VisibilityRuleJson { get; set; }

    public ICollection<FieldPermission> Permissions { get; set; } = new List<FieldPermission>();
}

/// <summary>Per-role field security (RBAC-03 / DYN-03). No row = role can view and edit.</summary>
public class FieldPermission
{
    public Guid FieldDefinitionId { get; set; }
    public FieldDefinition FieldDefinition { get; set; } = default!;
    public Guid RoleId { get; set; }
    public bool CanView { get; set; } = true;
    public bool CanEdit { get; set; } = true;
}

/// <summary>Saved grid layout: columns, filters, sort (DYN-11). OwnerUserId null = shared view.</summary>
public class GridView : TenantEntity
{
    public CustomFieldEntity Entity { get; set; }
    public string Name { get; set; } = default!;
    public Guid? OwnerUserId { get; set; }
    public bool IsDefault { get; set; }
    public string? ColumnsJson { get; set; }
    public string? FiltersJson { get; set; }
    public string? SortJson { get; set; }
}
