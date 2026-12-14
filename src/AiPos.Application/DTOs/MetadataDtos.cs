using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AiPos.Domain.Enums;

namespace AiPos.Application.DTOs;

public sealed record VisibilityRuleDto(
    [Required] string Field,
    [Required] string Op,
    string? Value);

public sealed record FieldPermissionDto(Guid RoleId, bool CanView, bool CanEdit);

public sealed record FieldDefinitionDto(
    Guid Id,
    CustomFieldEntity Entity,
    string Key,
    string Label,
    string? LabelUrdu,
    FieldType Type,
    bool IsRequired,
    string? DefaultValue,
    int? MaxLength,
    string? MinValue,
    string? MaxValue,
    int? Decimals,
    string? RegexPattern,
    string? RegexMessage,
    IReadOnlyList<string> Options,
    string? LookupEntity,
    string? Formula,
    string? AllowedFileTypes,
    int? MaxFileSizeKb,
    string? HelpText,
    string? GroupName,
    int DisplayOrder,
    bool ShowOnPos,
    bool ShowOnReceipt,
    bool ShowInGrid,
    bool IsFilterable,
    bool IsSearchable,
    bool IncludeInImport,
    bool IsUnique,
    bool IsIndexed,
    bool IsRetired,
    VisibilityRuleDto? VisibilityRule,
    IReadOnlyList<FieldPermissionDto> Permissions);

public sealed record SaveFieldRequest(
    CustomFieldEntity Entity,
    [Required, RegularExpression("^[a-z][a-z0-9_]{1,39}$", ErrorMessage = "Key: lowercase letters, digits and _ (2-40 chars), starting with a letter.")]
    string Key,
    [Required, StringLength(100)] string Label,
    [StringLength(100)] string? LabelUrdu,
    FieldType Type,
    bool IsRequired,
    [StringLength(500)] string? DefaultValue,
    [Range(1, 4000)] int? MaxLength,
    [StringLength(50)] string? MinValue,
    [StringLength(50)] string? MaxValue,
    [Range(0, 6)] int? Decimals,
    [StringLength(300)] string? RegexPattern,
    [StringLength(200)] string? RegexMessage,
    List<string>? Options,
    [StringLength(50)] string? LookupEntity,
    [StringLength(500)] string? Formula,
    [StringLength(200)] string? AllowedFileTypes,
    [Range(1, 20480)] int? MaxFileSizeKb,
    [StringLength(300)] string? HelpText,
    [StringLength(100)] string? GroupName,
    int DisplayOrder,
    bool ShowOnPos,
    bool ShowOnReceipt,
    bool ShowInGrid,
    bool IsFilterable,
    bool IsSearchable,
    bool IncludeInImport,
    bool IsUnique,
    bool IsIndexed,
    VisibilityRuleDto? VisibilityRule,
    List<FieldPermissionDto>? Permissions);

/// <summary>A field as a form or grid should render it for the current user.</summary>
public sealed record FormFieldDto(FieldDefinitionDto Field, bool CanEdit);

public sealed record ReorderFieldsRequest([Required] List<Guid> OrderedIds);

public sealed record EntityInfoDto(CustomFieldEntity Entity, string Name, bool Available, int FieldCount, int MaxFields);

public sealed record FieldTemplateInfoDto(string Industry, IReadOnlyList<string> Fields);

public sealed record ApplyTemplateResultDto(int Created, int Skipped, IReadOnlyList<string> CreatedKeys);

public sealed record CustomFieldFilter(
    [Required] string Key,
    [Required] string Op,
    string? Value,
    List<string>? Values);

public sealed record GridViewDto(
    Guid Id, CustomFieldEntity Entity, string Name, bool IsShared, bool IsDefault, bool IsMine,
    JsonElement? Columns, JsonElement? Filters, JsonElement? Sort);

public sealed record SaveGridViewRequest(
    [Required, StringLength(100)] string Name,
    bool IsShared,
    bool IsDefault,
    JsonElement? Columns,
    JsonElement? Filters,
    JsonElement? Sort);

public sealed record FileUploadResultDto(string Url, string FileName, long SizeBytes, string ContentType);
