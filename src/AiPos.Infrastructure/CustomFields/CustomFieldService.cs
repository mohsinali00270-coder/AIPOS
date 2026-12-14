using System.Globalization;
using System.Net.Mail;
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

namespace AiPos.Infrastructure.CustomFields;

/// <summary>
/// Runtime engine for dynamic columns: validation, defaults, visibility rules, field security,
/// calculated formulas, uniqueness, lookups, read filtering and query filters. Scoped per request.
/// </summary>
public sealed class CustomFieldService(AppDbContext db, ICurrentUser me) : ICustomFieldService
{
    public static readonly string[] LookupEntities = ["Category", "Brand", "Store", "Unit", "Product", "Customer", "Supplier"];

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly Regex PhoneRegex = new(@"^[0-9+\-\s()]{5,20}$", RegexOptions.Compiled);
    private static readonly Regex ColorRegex = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);

    private readonly Dictionary<CustomFieldEntity, List<FieldDefinition>> _definitions = new();
    private List<Guid>? _roleIds;

    // ------------------------------------------------------------------ definitions & access
    public async Task<IReadOnlyList<FieldDefinition>> GetDefinitionsAsync(CustomFieldEntity entity, CancellationToken ct = default)
    {
        if (_definitions.TryGetValue(entity, out var cached)) return cached;

        var list = await db.FieldDefinitions.AsNoTracking()
            .Include(f => f.Permissions)
            .Where(f => f.Entity == entity && !f.IsRetired)
            .OrderBy(f => f.DisplayOrder).ThenBy(f => f.Label)
            .ToListAsync(ct);

        _definitions[entity] = list;
        return list;
    }

    public async Task<IReadOnlyList<(FieldDefinition Field, bool CanEdit)>> GetFormFieldsAsync(CustomFieldEntity entity, CancellationToken ct = default)
    {
        var defs = await GetDefinitionsAsync(entity, ct);
        var access = await GetAccessAsync(ct);
        return defs.Select(d => (d, access(d))).Where(x => x.Item2.View).Select(x => (x.d, x.Item2.Edit)).ToList();
    }

    public async Task<ICustomFieldReader> GetReaderAsync(CustomFieldEntity entity, CancellationToken ct = default)
    {
        var fields = await GetFormFieldsAsync(entity, ct);
        return new Reader(
            fields.Select(f => f.Field.Key).ToHashSet(StringComparer.Ordinal),
            fields.Where(f => f.Field.ShowOnPos).Select(f => f.Field.Key).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Owner and system code see/edit everything. Otherwise any of the user's roles granting access is enough.</summary>
    private async Task<Func<FieldDefinition, (bool View, bool Edit)>> GetAccessAsync(CancellationToken ct)
    {
        if (me.IsOwner || me.UserId is null) return _ => (true, true);

        _roleIds ??= await db.UserRoles.AsNoTracking()
            .Where(ur => ur.UserId == me.UserId)
            .Select(ur => ur.RoleId)
            .ToListAsync(ct);
        var roles = _roleIds;

        return f =>
        {
            if (roles.Count == 0 || f.Permissions.Count == 0) return (true, true);
            bool view = false, edit = false;
            foreach (var roleId in roles)
            {
                var p = f.Permissions.FirstOrDefault(x => x.RoleId == roleId);
                var canView = p?.CanView ?? true;
                view |= canView;
                edit |= canView && (p?.CanEdit ?? true);
            }
            return (view, edit);
        };
    }

    // ------------------------------------------------------------------ write path
    public async Task<string?> ValidateAndMergeAsync(
        CustomFieldEntity entity,
        Guid recordId,
        bool isNew,
        IDictionary<string, JsonElement>? incoming,
        string? existingJson,
        IReadOnlyDictionary<string, object?> coreValues,
        string errorPrefix = "customFields",
        CancellationToken ct = default)
    {
        var defs = await GetDefinitionsAsync(entity, ct);
        var access = await GetAccessAsync(ct);
        var byKey = defs.ToDictionary(d => d.Key, StringComparer.Ordinal);
        var errors = new Dictionary<string, List<string>>();
        void AddError(string key, string message)
        {
            var k = $"{errorPrefix}.{key}";
            if (!errors.TryGetValue(k, out var list)) errors[k] = list = [];
            list.Add(message);
        }

        // Start from what is stored (retired fields keep their data).
        var result = ParseObject(existingJson);

        // 1. Incoming values
        if (incoming is not null)
        {
            foreach (var (key, raw) in incoming)
            {
                if (!byKey.TryGetValue(key, out var def)) { AddError(key, "Unknown field."); continue; }
                if (def.Type == FieldType.Calculated) continue; // computed below

                var (value, error) = Normalize(def, raw);
                if (error is not null) { AddError(key, error); continue; }

                result.TryGetValue(key, out var current);
                var changed = !SameValue(result.ContainsKey(key) ? current : null, value);
                if (changed && !access(def).Edit) { AddError(key, $"You are not allowed to change '{def.Label}'."); continue; }

                if (value is null) result.Remove(key);
                else result[key] = value.Value;
            }
        }

        // 2. Defaults for new records
        if (isNew)
        {
            foreach (var def in defs.Where(d => d.DefaultValue is not null && d.Type != FieldType.Calculated && !result.ContainsKey(d.Key)))
            {
                var (value, _) = Normalize(def, DefaultAsElement(def));
                if (value is not null) result[def.Key] = value.Value;
            }
        }

        // 3. Context for rules and formulas: core values + custom values
        var context = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in coreValues) context[k] = v;
        foreach (var (k, v) in result) context[k] = ToObject(v);

        // 4. Required (only when the field is visible)
        foreach (var def in defs.Where(d => d.IsRequired && d.Type != FieldType.Calculated))
        {
            if (!VisibilityRules.IsVisible(ParseRule(def.VisibilityRuleJson), context)) continue;
            if (!result.TryGetValue(def.Key, out var v) || IsEmpty(v))
                AddError(def.Key, $"'{def.Label}' is required.");
        }

        // 5. Calculated fields
        foreach (var def in defs.Where(d => d.Type == FieldType.Calculated && !string.IsNullOrWhiteSpace(d.Formula)))
        {
            var value = FormulaEvaluator.Evaluate(def.Formula!, k => ToDecimal(context.GetValueOrDefault(k)), def.Decimals ?? 2);
            if (value is null) result.Remove(def.Key);
            else result[def.Key] = JsonSerializer.SerializeToElement(value.Value);
            context[def.Key] = value;
        }

        // 6. Uniqueness and lookups (database checks) — only when the earlier checks passed
        if (errors.Count == 0)
        {
            foreach (var def in defs.Where(d => d.IsUnique && result.ContainsKey(d.Key)))
            {
                var text = ToText(result[def.Key]);
                if (text is not null && await ValueExistsAsync(entity, def.Key, text, recordId, ct))
                    AddError(def.Key, $"'{def.Label}' value '{text}' is already used.");
            }

            foreach (var def in defs.Where(d => d.Type == FieldType.Lookup && result.ContainsKey(d.Key)))
            {
                if (Guid.TryParse(ToText(result[def.Key]), out var id) && !await LookupExistsAsync(def.LookupEntity, id, ct))
                    AddError(def.Key, $"Selected {def.LookupEntity} does not exist.");
            }
        }

        if (errors.Count > 0)
            throw new ValidationFailedException(errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));

        return result.Count == 0 ? null : JsonSerializer.Serialize(result);
    }

    public (JsonElement? Value, string? Error) Normalize(FieldDefinition def, JsonElement raw)
    {
        if (raw.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return (null, null);

        var text = raw.ValueKind switch
        {
            JsonValueKind.String => raw.GetString()?.Trim(),
            JsonValueKind.Number => raw.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };

        if (def.Type == FieldType.MultiSelect) return NormalizeMulti(def, raw);
        if (def.Type == FieldType.Calculated) return (null, "Calculated fields are read-only.");
        if (text is null) return (null, "Invalid value type.");
        if (text.Length == 0) return (null, null);

        switch (def.Type)
        {
            case FieldType.Text or FieldType.LongText or FieldType.Barcode or FieldType.File
                or FieldType.Email or FieldType.Url or FieldType.Phone or FieldType.Color:
            {
                var max = def.MaxLength ?? (def.Type == FieldType.LongText ? 4000 : 255);
                if (text.Length > max) return (null, $"Maximum {max} characters.");

                var formatError = def.Type switch
                {
                    FieldType.Email when !MailAddress.TryCreate(text, out _) => "Invalid email address.",
                    FieldType.Url when !(Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") => "Invalid URL.",
                    FieldType.Phone when !PhoneRegex.IsMatch(text) => "Invalid phone number.",
                    FieldType.Color when !ColorRegex.IsMatch(text) => "Use a hex color like #1A2B3C.",
                    FieldType.File when !FileTypeAllowed(def, text) => $"Allowed file types: {def.AllowedFileTypes}.",
                    _ => null
                };
                if (formatError is not null) return (null, formatError);

                if (!string.IsNullOrEmpty(def.RegexPattern))
                {
                    try
                    {
                        if (!Regex.IsMatch(text, def.RegexPattern, RegexOptions.None, RegexTimeout))
                            return (null, def.RegexMessage ?? "Invalid format.");
                    }
                    catch (RegexMatchTimeoutException) { return (null, "Value could not be validated."); }
                }
                return (Element(text), null);
            }

            case FieldType.Number:
            {
                if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    return (null, "Must be a whole number.");
                var rangeError = RangeError(def, n);
                return rangeError is null ? (Element(n), null) : (null, rangeError);
            }

            case FieldType.Decimal or FieldType.Currency:
            {
                if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                    return (null, "Must be a number.");
                d = Math.Round(d, def.Type == FieldType.Currency ? 2 : def.Decimals ?? 2, MidpointRounding.AwayFromZero);
                var rangeError = RangeError(def, d);
                return rangeError is null ? (Element(d), null) : (null, rangeError);
            }

            case FieldType.Rating:
            {
                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) || r < 1 || r > 5)
                    return (null, "Rating must be 1 to 5.");
                return (Element(r), null);
            }

            case FieldType.Date:
            {
                if (!TryDate(text, out var date)) return (null, "Invalid date. Use yyyy-MM-dd.");
                var iso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (def.MinValue is not null && TryDate(def.MinValue, out var min) && date < min) return (null, $"Date must be on or after {min:yyyy-MM-dd}.");
                if (def.MaxValue is not null && TryDate(def.MaxValue, out var max) && date > max) return (null, $"Date must be on or before {max:yyyy-MM-dd}.");
                return (Element(iso), null);
            }

            case FieldType.DateTime:
            {
                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
                    return (null, "Invalid date/time.");
                return (Element(dt.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture)), null);
            }

            case FieldType.Boolean:
                return text.ToLowerInvariant() switch
                {
                    "true" or "1" or "yes" or "y" => (Element(true), null),
                    "false" or "0" or "no" or "n" => (Element(false), null),
                    _ => (null, "Must be true or false.")
                };

            case FieldType.Dropdown:
            {
                var match = Options(def).FirstOrDefault(o => string.Equals(o, text, StringComparison.OrdinalIgnoreCase));
                return match is null ? (null, $"'{text}' is not one of the options.") : (Element(match), null);
            }

            case FieldType.Lookup:
                return Guid.TryParse(text, out var id) ? (Element(id.ToString()), null) : (null, "Must be a valid id.");

            default:
                return (null, "Unsupported field type.");
        }
    }

    private static (JsonElement? Value, string? Error) NormalizeMulti(FieldDefinition def, JsonElement raw)
    {
        IEnumerable<string> items = raw.ValueKind switch
        {
            JsonValueKind.Array => raw.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : x.GetRawText()),
            JsonValueKind.String => (raw.GetString() ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            _ => []
        };

        var options = Options(def);
        var chosen = new List<string>();
        foreach (var item in items)
        {
            var match = options.FirstOrDefault(o => string.Equals(o, item.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is null) return (null, $"'{item}' is not one of the options.");
            if (!chosen.Contains(match)) chosen.Add(match);
        }
        return chosen.Count == 0 ? (null, null) : (Element(chosen), null);
    }

    // ------------------------------------------------------------------ query path
    public IQueryable<T> ApplyFilters<T>(IQueryable<T> query, CustomFieldEntity entity, IEnumerable<CustomFieldFilter>? filters,
        IReadOnlyList<FieldDefinition> definitions) where T : TenantEntity
    {
        if (filters is null) return query;
        foreach (var f in filters)
        {
            var def = definitions.FirstOrDefault(d => d.Key == f.Key)
                      ?? throw new BadRequestException($"Unknown custom field '{f.Key}'.");
            if (!def.IsFilterable) throw new BadRequestException($"Field '{def.Label}' is not filterable.");
            query = query.Where(CustomFieldExpressions.Filter<T>(def, f));
        }
        return query;
    }

    public IQueryable<T> OrderBy<T>(IQueryable<T> query, FieldDefinition field, bool descending) where T : TenantEntity
        => CustomFieldExpressions.OrderBy(query, field, descending);

    // ------------------------------------------------------------------ database checks
    private Task<bool> ValueExistsAsync(CustomFieldEntity entity, string key, string value, Guid excludeId, CancellationToken ct)
        => entity switch
        {
            CustomFieldEntity.Product => Exists(db.Products, key, value, excludeId, ct),
            CustomFieldEntity.ProductVariant => Exists(db.ProductVariants, key, value, excludeId, ct),
            CustomFieldEntity.Category => Exists(db.Categories, key, value, excludeId, ct),
            CustomFieldEntity.Brand => Exists(db.Brands, key, value, excludeId, ct),
            CustomFieldEntity.Store => Exists(db.Stores, key, value, excludeId, ct),
            CustomFieldEntity.Customer => Exists(db.Customers, key, value, excludeId, ct),
            CustomFieldEntity.Sale => Exists(db.Sales, key, value, excludeId, ct),
            CustomFieldEntity.Supplier => Exists(db.Suppliers, key, value, excludeId, ct),
            _ => Task.FromResult(false)
        };

    private static Task<bool> Exists<T>(IQueryable<T> set, string key, string value, Guid excludeId, CancellationToken ct) where T : TenantEntity
        => set.Where(CustomFieldExpressions.KeyEquals<T>(key, value)).Where(e => e.Id != excludeId).AnyAsync(ct);

    private Task<bool> LookupExistsAsync(string? entity, Guid id, CancellationToken ct) => entity switch
    {
        "Category" => db.Categories.AnyAsync(x => x.Id == id, ct),
        "Brand" => db.Brands.AnyAsync(x => x.Id == id, ct),
        "Store" => db.Stores.AnyAsync(x => x.Id == id, ct),
        "Unit" => db.Units.AnyAsync(x => x.Id == id, ct),
        "Product" => db.Products.AnyAsync(x => x.Id == id, ct),
        "Customer" => db.Customers.AnyAsync(x => x.Id == id, ct),
        "Supplier" => db.Suppliers.AnyAsync(x => x.Id == id, ct),
        _ => Task.FromResult(false)
    };

    // ------------------------------------------------------------------ helpers
    public static IReadOnlyList<string> Options(FieldDefinition def)
        => string.IsNullOrWhiteSpace(def.OptionsJson) ? [] : JsonSerializer.Deserialize<List<string>>(def.OptionsJson) ?? [];

    public static VisibilityRuleDto? ParseRule(string? json)
        => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<VisibilityRuleDto>(json, JsonOptions);

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static JsonElement DefaultAsElement(FieldDefinition def)
    {
        var value = def.DefaultValue!.Trim();
        if (value.Equals("today", StringComparison.OrdinalIgnoreCase))
            value = def.Type == FieldType.DateTime
                ? DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture)
                : DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return Element(value);
    }

    private static Dictionary<string, JsonElement> ParseObject(string? json)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return result;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
        foreach (var p in doc.RootElement.EnumerateObject()) result[p.Name] = p.Value.Clone();
        return result;
    }

    private static JsonElement Element<TValue>(TValue value) => JsonSerializer.SerializeToElement(value);

    private static bool SameValue(JsonElement? a, JsonElement? b)
        => (a is null && b is null) || (a is not null && b is not null && a.Value.GetRawText() == b.Value.GetRawText());

    private static bool IsEmpty(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()),
        JsonValueKind.Array => v.GetArrayLength() == 0,
        _ => false
    };

    public static object? ToObject(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.TryGetDecimal(out var d) ? d : (object)v.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => v.EnumerateArray().Select(x => x.ToString()).ToList(),
        _ => null
    };

    public static string? ToText(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static decimal? ToDecimal(object? v) => v switch
    {
        null => null,
        decimal d => d,
        int i => i,
        long l => l,
        double dbl => (decimal)dbl,
        string s when decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var p) => p,
        _ => null
    };

    private static string? RangeError(FieldDefinition def, decimal value)
    {
        if (def.MinValue is not null && decimal.TryParse(def.MinValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var min) && value < min)
            return $"Must be at least {min}.";
        if (def.MaxValue is not null && decimal.TryParse(def.MaxValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var max) && value > max)
            return $"Must be at most {max}.";
        return null;
    }

    private static bool TryDate(string text, out DateOnly date)
    {
        if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, out date)) return true;
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, out var dt)) { date = DateOnly.FromDateTime(dt); return true; }
        return false;
    }

    private static bool FileTypeAllowed(FieldDefinition def, string url)
    {
        if (string.IsNullOrWhiteSpace(def.AllowedFileTypes)) return true;
        var ext = Path.GetExtension(url.Split('?')[0]).TrimStart('.').ToLowerInvariant();
        return def.AllowedFileTypes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(a => a.TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class Reader(HashSet<string> visible, HashSet<string> pos) : ICustomFieldReader
    {
        public Dictionary<string, JsonElement> Read(string? json) => Filter(json, visible);
        public Dictionary<string, JsonElement> ReadPosFields(string? json) => Filter(json, pos);

        private static Dictionary<string, JsonElement> Filter(string? json, HashSet<string> keys)
        {
            var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(json) || keys.Count == 0) return result;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (keys.Contains(p.Name)) result[p.Name] = p.Value.Clone();
            return result;
        }
    }
}
