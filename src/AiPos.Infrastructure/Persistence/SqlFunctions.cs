namespace AiPos.Infrastructure.Persistence;

/// <summary>SQL Server JSON functions mapped for LINQ (registered in AppDbContext).</summary>
public static class SqlFunctions
{
    /// <summary>JSON_VALUE(json, path): scalar value as text.</summary>
    public static string? JsonValue(string? json, string path)
        => throw new NotSupportedException("Only for use in LINQ to Entities queries.");

    /// <summary>JSON_QUERY(json, path): object or array as JSON text (used for multi-select).</summary>
    public static string? JsonQuery(string? json, string path)
        => throw new NotSupportedException("Only for use in LINQ to Entities queries.");
}
