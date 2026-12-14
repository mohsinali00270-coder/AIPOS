using System.Text.Json;
using AiPos.Application.DTOs;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;

namespace AiPos.Application.Interfaces;

/// <summary>Reads custom field JSON for the current user: hides retired and not-viewable fields.</summary>
public interface ICustomFieldReader
{
    Dictionary<string, JsonElement> Read(string? json);

    /// <summary>Only fields flagged ShowOnPos (for the register screen).</summary>
    Dictionary<string, JsonElement> ReadPosFields(string? json);
}

public interface ICustomFieldService
{
    /// <summary>Active (not retired) definitions for an entity, ordered for display.</summary>
    Task<IReadOnlyList<FieldDefinition>> GetDefinitionsAsync(CustomFieldEntity entity, CancellationToken ct = default);

    /// <summary>Fields the current user can see, with their edit right.</summary>
    Task<IReadOnlyList<(FieldDefinition Field, bool CanEdit)>> GetFormFieldsAsync(CustomFieldEntity entity, CancellationToken ct = default);

    Task<ICustomFieldReader> GetReaderAsync(CustomFieldEntity entity, CancellationToken ct = default);

    /// <summary>
    /// Validates incoming values, applies defaults, visibility rules, field security, formulas and uniqueness,
    /// merges with existing JSON and returns the JSON to store. Throws ValidationFailedException.
    /// </summary>
    Task<string?> ValidateAndMergeAsync(
        CustomFieldEntity entity,
        Guid recordId,
        bool isNew,
        IDictionary<string, JsonElement>? incoming,
        string? existingJson,
        IReadOnlyDictionary<string, object?> coreValues,
        string errorPrefix = "customFields",
        CancellationToken ct = default);

    /// <summary>Converts one raw value to its stored form, or returns an error message.</summary>
    (JsonElement? Value, string? Error) Normalize(FieldDefinition field, JsonElement raw);

    /// <summary>Applies custom-field filters to a query (uses JSON_VALUE; index used when the field is indexed).</summary>
    IQueryable<T> ApplyFilters<T>(IQueryable<T> query, CustomFieldEntity entity, IEnumerable<CustomFieldFilter>? filters,
        IReadOnlyList<FieldDefinition> definitions) where T : Domain.Common.TenantEntity;

    /// <summary>Sorts by a custom field key.</summary>
    IQueryable<T> OrderBy<T>(IQueryable<T> query, FieldDefinition field, bool descending) where T : Domain.Common.TenantEntity;
}

public interface IFileStorage
{
    Task<FileUploadResultDto> SaveAsync(Stream content, string fileName, string contentType, string folder, CancellationToken ct = default);
}

public interface IPricingService
{
    Task<ResolvedPriceDto> ResolveAsync(Guid variantId, Guid? storeId, string? customerGroup, DateTime? at, CancellationToken ct = default);
}
