using System.Globalization;
using AiPos.Application.DTOs;

namespace AiPos.Application.CustomFields;

/// <summary>Evaluates "show this field only when..." rules against core + custom values.</summary>
public static class VisibilityRules
{
    public static readonly string[] Operators = ["eq", "neq", "in", "notIn", "empty", "notEmpty", "gt", "lt", "contains"];

    public static bool IsValidOperator(string op) => Operators.Contains(op);

    public static bool IsVisible(VisibilityRuleDto? rule, IReadOnlyDictionary<string, object?> values)
    {
        if (rule is null) return true;
        values.TryGetValue(rule.Field, out var raw);
        var actual = ToText(raw);
        var expected = rule.Value ?? "";

        return rule.Op switch
        {
            "eq" => string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
            "neq" => !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
            "in" => Split(expected).Contains(actual ?? "", StringComparer.OrdinalIgnoreCase),
            "notIn" => !Split(expected).Contains(actual ?? "", StringComparer.OrdinalIgnoreCase),
            "empty" => string.IsNullOrEmpty(actual),
            "notEmpty" => !string.IsNullOrEmpty(actual),
            "contains" => actual?.Contains(expected, StringComparison.OrdinalIgnoreCase) == true,
            "gt" => Compare(actual, expected) > 0,
            "lt" => Compare(actual, expected) < 0,
            _ => true
        };
    }

    private static string[] Split(string s) => s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static int Compare(string? a, string b)
    {
        if (decimal.TryParse(a, NumberStyles.Any, CultureInfo.InvariantCulture, out var x) &&
            decimal.TryParse(b, NumberStyles.Any, CultureInfo.InvariantCulture, out var y))
            return x.CompareTo(y);
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ToText(object? v) => v switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable<string> list => string.Join(",", list),
        _ => v.ToString()
    };
}
