using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Domain.Common;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;

namespace AiPos.Infrastructure.CustomFields;

/// <summary>Builds EF-translatable predicates and sort keys over the CustomFields JSON column.</summary>
public static class CustomFieldExpressions
{
    private static readonly MethodInfo JsonValueMethod = typeof(SqlFunctions).GetMethod(nameof(SqlFunctions.JsonValue))!;
    private static readonly MethodInfo JsonQueryMethod = typeof(SqlFunctions).GetMethod(nameof(SqlFunctions.JsonQuery))!;
    private static readonly MethodInfo ToDoubleMethod = typeof(Convert).GetMethod(nameof(Convert.ToDouble), [typeof(string)])!;
    private static readonly MethodInfo ContainsMethod = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
    private static readonly MethodInfo StartsWithMethod = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string)])!;
    private static readonly MethodInfo CompareMethod = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;

    public static readonly string[] Operators = ["eq", "neq", "contains", "startsWith", "in", "gt", "gte", "lt", "lte", "between", "empty", "notEmpty"];

    public static bool IsNumeric(FieldType t) => t is FieldType.Number or FieldType.Decimal or FieldType.Currency or FieldType.Rating or FieldType.Calculated;

    /// <summary>Holder so EF sends the value as a SQL parameter instead of an inlined literal.</summary>
    private sealed class Holder<TValue>(TValue value)
    {
        public TValue Value { get; } = value;
    }

    private static Expression Param<TValue>(TValue value)
        => Expression.Property(Expression.Constant(new Holder<TValue>(value)), nameof(Holder<TValue>.Value));

    private static readonly Expression NullString = Expression.Constant(null, typeof(string));

    public static Expression<Func<T, bool>> KeyEquals<T>(string key, string value) where T : TenantEntity
    {
        var e = Expression.Parameter(typeof(T), "e");
        var jv = JsonValue(e, key);
        return Expression.Lambda<Func<T, bool>>(Expression.Equal(jv, Param(value)), e);
    }

    public static Expression<Func<T, bool>> Filter<T>(FieldDefinition def, CustomFieldFilter f) where T : TenantEntity
    {
        var e = Expression.Parameter(typeof(T), "e");
        var values = new List<string>();
        if (f.Values is { Count: > 0 }) values.AddRange(f.Values.Where(v => v is not null));
        else if (f.Value is not null) values.Add(f.Value);

        Expression body;
        if (def.Type == FieldType.MultiSelect)
        {
            var arr = Expression.Call(JsonQueryMethod, Expression.Property(e, nameof(TenantEntity.CustomFields)), Expression.Constant("$." + def.Key));
            body = f.Op switch
            {
                "empty" => Expression.Equal(arr, NullString),
                "notEmpty" => Expression.NotEqual(arr, NullString),
                "eq" or "in" or "contains" => AnyOf(values, v => Expression.AndAlso(
                    Expression.NotEqual(arr, NullString),
                    Expression.Call(arr, ContainsMethod, Param("\"" + v.Replace("\"", "\\\"") + "\"")))),
                _ => throw new BadRequestException($"Operator '{f.Op}' is not supported for multi-select field '{def.Key}'.")
            };
            return Expression.Lambda<Func<T, bool>>(body, e);
        }

        var jv = JsonValue(e, def.Key);
        var numeric = IsNumeric(def.Type);
        string First() => values.FirstOrDefault() ?? throw new BadRequestException($"A value is required for filter '{def.Key}'.");

        body = f.Op switch
        {
            "empty" => Expression.Equal(jv, NullString),
            "notEmpty" => Expression.NotEqual(jv, NullString),
            "eq" => numeric ? NumberCompare(jv, ExpressionType.Equal, First()) : Expression.Equal(jv, Param(Canon(def, First()))),
            "neq" => Expression.OrElse(Expression.Equal(jv, NullString),
                numeric ? NumberCompare(jv, ExpressionType.NotEqual, First()) : Expression.NotEqual(jv, Param(Canon(def, First())))),
            "contains" => Expression.AndAlso(Expression.NotEqual(jv, NullString), Expression.Call(jv, ContainsMethod, Param(First()))),
            "startsWith" => Expression.AndAlso(Expression.NotEqual(jv, NullString), Expression.Call(jv, StartsWithMethod, Param(First()))),
            "in" => AnyOf(values, v => numeric ? NumberCompare(jv, ExpressionType.Equal, v) : Expression.Equal(jv, Param(Canon(def, v)))),
            "gt" => Range(def, jv, ExpressionType.GreaterThan, First()),
            "gte" => Range(def, jv, ExpressionType.GreaterThanOrEqual, First()),
            "lt" => Range(def, jv, ExpressionType.LessThan, First()),
            "lte" => Range(def, jv, ExpressionType.LessThanOrEqual, First()),
            "between" when values.Count == 2 => Expression.AndAlso(
                Range(def, jv, ExpressionType.GreaterThanOrEqual, values[0]),
                Range(def, jv, ExpressionType.LessThanOrEqual, values[1])),
            "between" => throw new BadRequestException($"'between' needs two values for filter '{def.Key}'."),
            _ => throw new BadRequestException($"Unknown operator '{f.Op}'. Use: {string.Join(", ", Operators)}.")
        };

        return Expression.Lambda<Func<T, bool>>(body, e);
    }

    public static IQueryable<T> OrderBy<T>(IQueryable<T> query, FieldDefinition def, bool descending) where T : TenantEntity
    {
        var e = Expression.Parameter(typeof(T), "e");
        var jv = JsonValue(e, def.Key);
        if (IsNumeric(def.Type))
        {
            var key = Expression.Lambda<Func<T, double>>(Expression.Call(ToDoubleMethod, jv), e);
            return descending ? query.OrderByDescending(key) : query.OrderBy(key);
        }
        var text = Expression.Lambda<Func<T, string?>>(jv, e);
        return descending ? query.OrderByDescending(text) : query.OrderBy(text);
    }

    // ------------------------------------------------------------------ helpers
    private static Expression JsonValue(ParameterExpression e, string key)
        => Expression.Call(JsonValueMethod, Expression.Property(e, nameof(TenantEntity.CustomFields)), Expression.Constant("$." + key));

    private static Expression AnyOf(List<string> values, Func<string, Expression> make)
    {
        if (values.Count == 0) throw new BadRequestException("At least one value is required.");
        Expression? body = null;
        foreach (var v in values)
        {
            var part = make(v);
            body = body is null ? part : Expression.OrElse(body, part);
        }
        return body!;
    }

    private static Expression NumberCompare(Expression jv, ExpressionType op, string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            throw new BadRequestException($"'{value}' is not a number.");
        return Expression.MakeBinary(op, Expression.Call(ToDoubleMethod, jv), Param(number));
    }

    private static Expression Range(FieldDefinition def, Expression jv, ExpressionType op, string value)
    {
        if (IsNumeric(def.Type)) return NumberCompare(jv, op, value);

        // Dates are stored as ISO text, so text comparison orders them correctly.
        var compare = Expression.Call(CompareMethod, jv, Param(Canon(def, value)));
        return Expression.AndAlso(Expression.NotEqual(jv, NullString), Expression.MakeBinary(op, compare, Expression.Constant(0)));
    }

    /// <summary>Puts a filter value into the same form values are stored in.</summary>
    private static string Canon(FieldDefinition def, string value) => def.Type switch
    {
        FieldType.Boolean => value.Trim().ToLowerInvariant() is "true" or "1" or "yes" ? "true" : "false",
        FieldType.Date when DateOnly.TryParse(value, CultureInfo.InvariantCulture, out var d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        FieldType.Date when DateTime.TryParse(value, CultureInfo.InvariantCulture, out var dt) => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        FieldType.DateTime when DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt2)
            => dt2.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
        _ => value.Trim()
    };
}
