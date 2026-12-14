using System.Text.Json;
using System.Text.RegularExpressions;
using AiPos.Application.Common;
using AiPos.Application.CustomFields;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Common;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.CustomFields;

/// <summary>Create / change / retire dynamic column definitions safely (DYN-01..12).</summary>
public sealed class CustomFieldAdminService(
    AppDbContext db,
    ICurrentUser me,
    ICustomFieldService fields,
    ILogger<CustomFieldAdminService> logger)
{
    private static readonly Regex KeyRegex = new("^[a-z][a-z0-9_]{1,39}$", RegexOptions.Compiled);

    /// <summary>Entities whose records exist in this phase. Others can be defined once their module ships.</summary>
    public static readonly IReadOnlyDictionary<CustomFieldEntity, string> Tables = new Dictionary<CustomFieldEntity, string>
    {
        [CustomFieldEntity.Product] = "Products",
        [CustomFieldEntity.ProductVariant] = "ProductVariants",
        [CustomFieldEntity.Category] = "Categories",
        [CustomFieldEntity.Brand] = "Brands",
        [CustomFieldEntity.Store] = "Stores",
        [CustomFieldEntity.Customer] = "Customers",
        [CustomFieldEntity.Sale] = "Sales",
        [CustomFieldEntity.SaleLine] = "SaleLines",
        [CustomFieldEntity.Supplier] = "Suppliers"
    };

    /// <summary>Core properties per entity. Reserved as keys; usable in visibility rules and formulas.</summary>
    public static readonly IReadOnlyDictionary<CustomFieldEntity, string[]> CoreKeys = new Dictionary<CustomFieldEntity, string[]>
    {
        [CustomFieldEntity.Product] = ["name", "nameUrdu", "description", "categoryId", "brandId", "baseUnitId", "taxGroupId", "type", "trackStock", "isActive"],
        [CustomFieldEntity.ProductVariant] = ["sku", "name", "costPrice", "salePrice", "mrp", "isActive", "productId"],
        [CustomFieldEntity.Category] = ["name", "parentId", "isActive", "code"],
        [CustomFieldEntity.Brand] = ["name", "isActive"],
        [CustomFieldEntity.Store] = ["code", "name", "city", "isActive"],
        [CustomFieldEntity.Customer] = ["name", "phone", "customerGroup", "city", "isActive", "balance", "creditLimit"],
        [CustomFieldEntity.Sale] = ["total", "customerId", "storeId"],
        [CustomFieldEntity.SaleLine] = ["sku", "quantity", "unitPrice"],
        [CustomFieldEntity.Supplier] = ["name", "city", "isActive", "balance"]
    };

    private static readonly Dictionary<CustomFieldEntity, string[]> CoreNumericKeys = new()
    {
        [CustomFieldEntity.ProductVariant] = ["costPrice", "salePrice", "mrp"],
        [CustomFieldEntity.Sale] = ["total"],
        [CustomFieldEntity.SaleLine] = ["quantity", "unitPrice"]
    };

    private static readonly FieldType[] NotIndexable = [FieldType.LongText, FieldType.MultiSelect, FieldType.File];
    private static readonly FieldType[] NotUnique = [FieldType.LongText, FieldType.MultiSelect, FieldType.File, FieldType.Calculated, FieldType.Boolean];

    public static int MaxFieldsPerEntity(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.Trial or SubscriptionPlan.Starter => 20,
        SubscriptionPlan.Standard => 50,
        _ => 200
    };

    public static bool IsAvailable(CustomFieldEntity entity) => Tables.ContainsKey(entity);

    // ------------------------------------------------------------------ queries
    public async Task<IReadOnlyList<FieldDefinitionDto>> ListAsync(CustomFieldEntity? entity, bool includeRetired, CancellationToken ct)
    {
        var q = db.FieldDefinitions.AsNoTracking().Include(f => f.Permissions).AsQueryable();
        if (entity is CustomFieldEntity e) q = q.Where(f => f.Entity == e);
        if (!includeRetired) q = q.Where(f => !f.IsRetired);
        var list = await q.OrderBy(f => f.Entity).ThenBy(f => f.DisplayOrder).ThenBy(f => f.Label).ToListAsync(ct);
        return list.Select(ToDto).ToList();
    }

    public async Task<FieldDefinitionDto> GetAsync(Guid id, CancellationToken ct)
        => ToDto(await LoadAsync(id, ct, tracking: false));

    // ------------------------------------------------------------------ commands
    public async Task<FieldDefinitionDto> CreateAsync(SaveFieldRequest r, CancellationToken ct)
    {
        if (!KeyRegex.IsMatch(r.Key)) throw new BadRequestException("Invalid key.");
        await EnsureLimitAsync(r.Entity, ct);
        if (await db.FieldDefinitions.AnyAsync(f => f.Entity == r.Entity && f.Key == r.Key, ct))
            throw new ConflictException($"A field with key '{r.Key}' already exists on {r.Entity}.");

        var def = new FieldDefinition { Entity = r.Entity, Key = r.Key };
        Apply(def, r);
        def.DisplayOrder = r.DisplayOrder != 0 ? r.DisplayOrder
            : (await db.FieldDefinitions.Where(f => f.Entity == r.Entity).MaxAsync(f => (int?)f.DisplayOrder, ct) ?? 0) + 10;

        await ValidateDefinitionAsync(def, r.Permissions, ct);
        SyncPermissions(def, r.Permissions);

        db.FieldDefinitions.Add(def);
        await db.SaveChangesAsync(ct);

        if (def.IsIndexed) await EnsureIndexAsync(def.Entity, def.Key, ct);
        return ToDto(def);
    }

    public async Task<FieldDefinitionDto> UpdateAsync(Guid id, SaveFieldRequest r, CancellationToken ct)
    {
        var def = await LoadAsync(id, ct, tracking: true);
        if (r.Entity != def.Entity || r.Key != def.Key)
            throw new BadRequestException("Entity and key cannot be changed. Create a new field instead.");

        var oldType = def.Type;
        var wasIndexed = def.IsIndexed;

        Apply(def, r);
        await ValidateDefinitionAsync(def, r.Permissions, ct);

        if (oldType != def.Type) await EnsureTypeChangeIsSafeAsync(def, oldType, ct);
        if (def.IsUnique) await EnsureNoDuplicatesAsync(def, ct);

        SyncPermissions(def, r.Permissions);
        await db.SaveChangesAsync(ct);

        if (def.IsIndexed && !wasIndexed) await EnsureIndexAsync(def.Entity, def.Key, ct);
        if (!def.IsIndexed && wasIndexed) await DropIndexIfUnusedAsync(def, ct);
        return ToDto(def);
    }

    /// <summary>Hide the field everywhere but keep stored values (DYN-06).</summary>
    public async Task RetireAsync(Guid id, bool retire, CancellationToken ct)
    {
        var def = await LoadAsync(id, ct, tracking: true);
        if (!retire) await EnsureLimitAsync(def.Entity, ct);
        def.IsRetired = retire;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Delete is allowed only when no record holds a value; otherwise retire.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var def = await LoadAsync(id, ct, tracking: true);
        var values = await StoredValuesAsync(def.Entity, def.Key, def.Type == FieldType.MultiSelect, 1, ct);
        if (values.Count > 0)
            throw new BadRequestException($"'{def.Label}' has data. Retire it instead of deleting.");

        var indexed = def.IsIndexed;
        db.FieldPermissions.RemoveRange(def.Permissions);
        db.FieldDefinitions.Remove(def); // soft delete; the key can be reused
        await db.SaveChangesAsync(ct);
        if (indexed) await DropIndexIfUnusedAsync(def, ct);
    }

    public async Task ReorderAsync(CustomFieldEntity entity, List<Guid> orderedIds, CancellationToken ct)
    {
        var defs = await db.FieldDefinitions.Where(f => f.Entity == entity).ToListAsync(ct);
        for (var i = 0; i < orderedIds.Count; i++)
        {
            var def = defs.FirstOrDefault(d => d.Id == orderedIds[i]) ?? throw new NotFoundException("Field", orderedIds[i]);
            def.DisplayOrder = (i + 1) * 10;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<ApplyTemplateResultDto> ApplyTemplateAsync(string industry, CancellationToken ct)
    {
        if (!FieldTemplates.ByIndustry.TryGetValue(industry, out var template))
            throw new NotFoundException("Template", industry);

        var created = new List<string>();
        var skipped = 0;
        foreach (var t in template)
        {
            if (await db.FieldDefinitions.AnyAsync(f => f.Entity == t.Entity && f.Key == t.Key, ct)) { skipped++; continue; }

            var req = new SaveFieldRequest(
                t.Entity, t.Key, t.Label, t.LabelUrdu, t.Type, t.IsRequired, null, null, t.MinValue, t.MaxValue,
                t.Type == FieldType.Calculated ? 2 : null, null, null, t.Options?.ToList(),
                null, t.Formula, null, null, null, t.GroupName, 0,
                t.ShowOnPos, t.ShowOnReceipt, ShowInGrid: true, IsFilterable: true, IsSearchable: false,
                IncludeInImport: t.Type != FieldType.Calculated, IsUnique: false, t.IsIndexed, null, null);

            try
            {
                await CreateAsync(req, ct);
                created.Add($"{t.Entity}.{t.Key}");
            }
            catch (ForbiddenException) { skipped++; } // plan limit reached
        }
        return new ApplyTemplateResultDto(created.Count, skipped, created);
    }

    // ------------------------------------------------------------------ validation
    private async Task ValidateDefinitionAsync(FieldDefinition def, List<FieldPermissionDto>? permissions, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        void Error(string field, string message) => errors[field] = [message];

        if (!IsAvailable(def.Entity))
            Error("entity", $"{def.Entity} fields become available when that module ships.");

        if (CoreKeys.TryGetValue(def.Entity, out var core) && core.Contains(def.Key, StringComparer.OrdinalIgnoreCase))
            Error("key", $"'{def.Key}' is a built-in field name.");

        var options = CustomFieldService.Options(def);
        if (def.Type is FieldType.Dropdown or FieldType.MultiSelect)
        {
            if (options.Count == 0) Error("options", "Add at least one option.");
            else if (options.Count > 200) Error("options", "Maximum 200 options.");
            else if (options.Any(o => string.IsNullOrWhiteSpace(o) || o.Length > 100)) Error("options", "Options must be 1-100 characters.");
            else if (options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Count) Error("options", "Options must be unique.");
        }

        if (def.Type == FieldType.Lookup && (def.LookupEntity is null || !CustomFieldService.LookupEntities.Contains(def.LookupEntity)))
            Error("lookupEntity", $"Choose one of: {string.Join(", ", CustomFieldService.LookupEntities)}.");

        if (def.Type == FieldType.Calculated)
        {
            if (string.IsNullOrWhiteSpace(def.Formula)) Error("formula", "A formula is required.");
            else
            {
                try
                {
                    var refs = FormulaEvaluator.Validate(def.Formula);
                    var numericCustom = await db.FieldDefinitions.AsNoTracking()
                        .Where(f => f.Entity == def.Entity && f.Id != def.Id && !f.IsRetired)
                        .Select(f => new { f.Key, f.Type }).ToListAsync(ct);
                    var allowed = numericCustom.Where(f => CustomFieldExpressions.IsNumeric(f.Type)).Select(f => f.Key)
                        .Concat(CoreNumericKeys.GetValueOrDefault(def.Entity) ?? []).ToHashSet();
                    var unknown = refs.Where(x => !allowed.Contains(x)).ToList();
                    if (unknown.Count > 0)
                        Error("formula", $"Unknown or non-numeric reference(s): {string.Join(", ", unknown)}. Allowed: {string.Join(", ", allowed)}.");
                }
                catch (FormatException ex) { Error("formula", ex.Message); }
            }
            def.IsRequired = false;
        }

        if (!string.IsNullOrEmpty(def.RegexPattern))
        {
            try { _ = new Regex(def.RegexPattern, RegexOptions.None, TimeSpan.FromMilliseconds(200)); }
            catch (ArgumentException) { Error("regexPattern", "Invalid regular expression."); }
        }

        if (def.IsUnique && NotUnique.Contains(def.Type)) Error("isUnique", $"{def.Type} fields cannot be unique.");
        if (def.IsIndexed && NotIndexable.Contains(def.Type)) Error("isIndexed", $"{def.Type} fields cannot be indexed.");

        var rule = CustomFieldService.ParseRule(def.VisibilityRuleJson);
        if (rule is not null && (string.IsNullOrWhiteSpace(rule.Field) || !VisibilityRules.IsValidOperator(rule.Op)))
            Error("visibilityRule", $"Rule needs a field and one of: {string.Join(", ", VisibilityRules.Operators)}.");
        if (rule is not null && rule.Field == def.Key)
            Error("visibilityRule", "A field cannot depend on itself.");

        if (def.DefaultValue is not null && def.Type != FieldType.Calculated && !def.DefaultValue.Equals("today", StringComparison.OrdinalIgnoreCase))
        {
            var (_, error) = fields.Normalize(def, JsonSerializer.SerializeToElement(def.DefaultValue));
            if (error is not null) Error("defaultValue", error);
        }

        if (permissions is { Count: > 0 })
        {
            var roleIds = permissions.Select(p => p.RoleId).Distinct().ToList();
            var found = await db.Roles.CountAsync(r => roleIds.Contains(r.Id), ct);
            if (found != roleIds.Count) Error("permissions", "One or more roles do not exist.");
        }

        if (errors.Count > 0) throw new ValidationFailedException(errors);
    }

    /// <summary>Blocks a type change when stored values would not convert (DYN-07); lists failing records.</summary>
    private async Task EnsureTypeChangeIsSafeAsync(FieldDefinition def, FieldType oldType, CancellationToken ct)
    {
        if (def.Type == FieldType.Calculated)
        {
            var any = await StoredValuesAsync(def.Entity, def.Key, oldType == FieldType.MultiSelect, 1, ct);
            if (any.Count > 0) throw new BadRequestException("A field with data cannot become Calculated. Create a new field.");
            return;
        }

        var values = await StoredValuesAsync(def.Entity, def.Key, oldType == FieldType.MultiSelect, 50_000, ct);
        var failing = new List<string>();
        foreach (var (id, raw) in values)
        {
            if (raw is null) continue;
            var element = oldType == FieldType.MultiSelect
                ? JsonDocument.Parse(raw).RootElement.Clone()
                : JsonSerializer.SerializeToElement(raw);
            var (_, error) = fields.Normalize(def, element);
            if (error is not null) failing.Add($"{id} ('{raw}')");
            if (failing.Count >= 20) break;
        }

        if (failing.Count > 0)
            throw new ValidationFailedException(new Dictionary<string, string[]>
            {
                ["type"] = [$"Cannot change {oldType} to {def.Type}: {failing.Count}+ record(s) have values that do not convert.", .. failing]
            });
    }

    private async Task EnsureNoDuplicatesAsync(FieldDefinition def, CancellationToken ct)
    {
        var values = await StoredValuesAsync(def.Entity, def.Key, false, 100_000, ct);
        var dupes = values.Where(v => v.Value is not null)
            .GroupBy(v => v.Value!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).Take(10).ToList();
        if (dupes.Count > 0)
            throw new BadRequestException($"Cannot make '{def.Label}' unique; duplicate values exist: {string.Join(", ", dupes)}.");
    }

    private async Task EnsureLimitAsync(CustomFieldEntity entity, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == me.TenantId, ct);
        var max = MaxFieldsPerEntity(tenant.Plan);
        var count = await db.FieldDefinitions.CountAsync(f => f.Entity == entity && !f.IsRetired, ct);
        if (count >= max) throw new ForbiddenException($"Your plan allows {max} custom fields per entity.");
    }

    // ------------------------------------------------------------------ data access
    private async Task<FieldDefinition> LoadAsync(Guid id, CancellationToken ct, bool tracking)
    {
        var q = db.FieldDefinitions.Include(f => f.Permissions).AsQueryable();
        if (!tracking) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Field", id);
    }

    private Task<List<(Guid Id, string? Value)>> StoredValuesAsync(CustomFieldEntity entity, string key, bool multi, int take, CancellationToken ct)
        => entity switch
        {
            CustomFieldEntity.Product => Values(db.Products, key, multi, take, ct),
            CustomFieldEntity.ProductVariant => Values(db.ProductVariants, key, multi, take, ct),
            CustomFieldEntity.Category => Values(db.Categories, key, multi, take, ct),
            CustomFieldEntity.Brand => Values(db.Brands, key, multi, take, ct),
            CustomFieldEntity.Store => Values(db.Stores, key, multi, take, ct),
            CustomFieldEntity.Customer => Values(db.Customers, key, multi, take, ct),
            CustomFieldEntity.Sale => Values(db.Sales, key, multi, take, ct),
            CustomFieldEntity.SaleLine => Values(db.SaleLines, key, multi, take, ct),
            CustomFieldEntity.Supplier => Values(db.Suppliers, key, multi, take, ct),
            _ => Task.FromResult(new List<(Guid, string?)>())
        };

    private static async Task<List<(Guid Id, string? Value)>> Values<T>(IQueryable<T> set, string key, bool multi, int take, CancellationToken ct)
        where T : TenantEntity
    {
        var path = "$." + key;
        var rows = multi
            ? await set.Select(e => new { e.Id, V = SqlFunctions.JsonQuery(e.CustomFields, path) }).Where(x => x.V != null).Take(take).ToListAsync(ct)
            : await set.Select(e => new { e.Id, V = SqlFunctions.JsonValue(e.CustomFields, path) }).Where(x => x.V != null).Take(take).ToListAsync(ct);
        return rows.Select(r => (r.Id, r.V)).ToList();
    }

    // ------------------------------------------------------------------ SQL indexes for "Indexed" fields (DYN-05)
    private async Task EnsureIndexAsync(CustomFieldEntity entity, string key, CancellationToken ct)
    {
        if (!Tables.TryGetValue(entity, out var table) || !KeyRegex.IsMatch(key)) return;
        var column = $"cf_{key}";
        var index = $"IX_{table}_{column}";

        // Key is validated by regex, so these identifiers are safe to embed.
        await db.Database.ExecuteSqlRawAsync(
            $"IF COL_LENGTH('dbo.{table}', '{column}') IS NULL " +
            $"ALTER TABLE dbo.[{table}] ADD [{column}] AS JSON_VALUE([CustomFields], '$.{key}');", ct);
        await db.Database.ExecuteSqlRawAsync(
            "SET ARITHABORT ON; " +
            $"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = '{index}' AND object_id = OBJECT_ID('dbo.{table}')) " +
            $"CREATE INDEX [{index}] ON dbo.[{table}] ([TenantId], [{column}]);", ct);

        logger.LogInformation("Custom field index {Index} ensured", index);
    }

    /// <summary>The computed column is shared by all tenants; drop it only when no tenant still indexes this key.</summary>
    private async Task DropIndexIfUnusedAsync(FieldDefinition def, CancellationToken ct)
    {
        if (!Tables.TryGetValue(def.Entity, out var table) || !KeyRegex.IsMatch(def.Key)) return;
        var stillUsed = await db.FieldDefinitions.IgnoreQueryFilters()
            .AnyAsync(f => f.Id != def.Id && !f.IsDeleted && f.IsIndexed && f.Entity == def.Entity && f.Key == def.Key, ct);
        if (stillUsed) return;

        var column = $"cf_{def.Key}";
        await db.Database.ExecuteSqlRawAsync(
            $"DROP INDEX IF EXISTS [IX_{table}_{column}] ON dbo.[{table}]; " +
            $"ALTER TABLE dbo.[{table}] DROP COLUMN IF EXISTS [{column}];", ct);
    }

    // ------------------------------------------------------------------ mapping
    private static void Apply(FieldDefinition f, SaveFieldRequest r)
    {
        f.Label = r.Label.Trim();
        f.LabelUrdu = r.LabelUrdu?.Trim();
        f.Type = r.Type;
        f.IsRequired = r.IsRequired;
        f.DefaultValue = string.IsNullOrWhiteSpace(r.DefaultValue) ? null : r.DefaultValue.Trim();
        f.MaxLength = r.MaxLength;
        f.MinValue = r.MinValue;
        f.MaxValue = r.MaxValue;
        f.Decimals = r.Decimals;
        f.RegexPattern = string.IsNullOrWhiteSpace(r.RegexPattern) ? null : r.RegexPattern;
        f.RegexMessage = r.RegexMessage;
        f.OptionsJson = r.Options is { Count: > 0 } ? JsonSerializer.Serialize(r.Options.Select(o => o.Trim())) : null;
        f.LookupEntity = r.LookupEntity;
        f.Formula = r.Formula;
        f.AllowedFileTypes = r.AllowedFileTypes;
        f.MaxFileSizeKb = r.MaxFileSizeKb;
        f.HelpText = r.HelpText;
        f.GroupName = r.GroupName;
        if (r.DisplayOrder != 0) f.DisplayOrder = r.DisplayOrder;
        f.ShowOnPos = r.ShowOnPos;
        f.ShowOnReceipt = r.ShowOnReceipt;
        f.ShowInGrid = r.ShowInGrid;
        f.IsFilterable = r.IsFilterable;
        f.IsSearchable = r.IsSearchable;
        f.IncludeInImport = r.IncludeInImport && r.Type != FieldType.Calculated;
        f.IsUnique = r.IsUnique;
        f.IsIndexed = r.IsIndexed;
        f.VisibilityRuleJson = r.VisibilityRule is null ? null : JsonSerializer.Serialize(r.VisibilityRule, CustomFieldService.JsonOptions);
    }

    private void SyncPermissions(FieldDefinition def, List<FieldPermissionDto>? wanted)
    {
        var target = (wanted ?? []).GroupBy(p => p.RoleId).Select(g => g.Last()).ToList();
        foreach (var existing in def.Permissions.Where(p => target.All(t => t.RoleId != p.RoleId)).ToList())
        {
            def.Permissions.Remove(existing);
            db.FieldPermissions.Remove(existing);
        }
        foreach (var t in target)
        {
            var existing = def.Permissions.FirstOrDefault(p => p.RoleId == t.RoleId);
            if (existing is null)
                def.Permissions.Add(new FieldPermission { FieldDefinitionId = def.Id, RoleId = t.RoleId, CanView = t.CanView, CanEdit = t.CanView && t.CanEdit });
            else
            {
                existing.CanView = t.CanView;
                existing.CanEdit = t.CanView && t.CanEdit;
            }
        }
    }

    public static FieldDefinitionDto ToDto(FieldDefinition f) => new(
        f.Id, f.Entity, f.Key, f.Label, f.LabelUrdu, f.Type, f.IsRequired, f.DefaultValue, f.MaxLength,
        f.MinValue, f.MaxValue, f.Decimals, f.RegexPattern, f.RegexMessage, CustomFieldService.Options(f),
        f.LookupEntity, f.Formula, f.AllowedFileTypes, f.MaxFileSizeKb, f.HelpText, f.GroupName, f.DisplayOrder,
        f.ShowOnPos, f.ShowOnReceipt, f.ShowInGrid, f.IsFilterable, f.IsSearchable, f.IncludeInImport,
        f.IsUnique, f.IsIndexed, f.IsRetired, CustomFieldService.ParseRule(f.VisibilityRuleJson),
        f.Permissions.Select(p => new FieldPermissionDto(p.RoleId, p.CanView, p.CanEdit)).ToList());
}
