using System.Globalization;
using System.Text;

namespace AiPos.Application.CustomFields;

/// <summary>
/// Safe arithmetic evaluator for Calculated fields. Supports numbers, {fieldKey} references,
/// + - * /, parentheses and unary minus. No functions, no code execution.
/// Example: ({salePrice} - {costPrice}) / {salePrice} * 100
/// </summary>
public static class FormulaEvaluator
{
    /// <summary>Returns the keys referenced by the formula, or throws FormatException if invalid.</summary>
    public static IReadOnlyList<string> Validate(string formula)
    {
        var parser = new Parser(Tokenize(formula), _ => 1m);
        try { parser.ParseAll(); }
        catch (DivideByZeroException) { /* syntax is fine; values decide at runtime */ }
        catch (OverflowException) { }
        return parser.References;
    }

    /// <summary>Evaluates the formula. Returns null when a reference is missing or a division by zero happens.</summary>
    public static decimal? Evaluate(string formula, Func<string, decimal?> resolve, int decimals = 2)
    {
        try
        {
            var parser = new Parser(Tokenize(formula), resolve);
            var value = parser.ParseAll();
            return value is null ? null : Math.Round(value.Value, decimals, MidpointRounding.AwayFromZero);
        }
        catch (DivideByZeroException) { return null; }
        catch (OverflowException) { return null; }
    }

    private enum Kind { Number, Ref, Op, LParen, RParen }

    private readonly record struct Token(Kind Kind, string Text);

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (char.IsDigit(c) || c == '.')
            {
                var sb = new StringBuilder();
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) sb.Append(s[i++]);
                tokens.Add(new Token(Kind.Number, sb.ToString()));
                continue;
            }

            if (c == '{')
            {
                var end = s.IndexOf('}', i);
                if (end < 0) throw new FormatException("Missing '}' in formula.");
                var name = s[(i + 1)..end].Trim();
                if (name.Length == 0 || !name.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
                    throw new FormatException($"Invalid reference '{{{name}}}'.");
                tokens.Add(new Token(Kind.Ref, name));
                i = end + 1;
                continue;
            }

            switch (c)
            {
                case '+' or '-' or '*' or '/': tokens.Add(new Token(Kind.Op, c.ToString())); break;
                case '(': tokens.Add(new Token(Kind.LParen, "(")); break;
                case ')': tokens.Add(new Token(Kind.RParen, ")")); break;
                default: throw new FormatException($"Unexpected character '{c}' in formula.");
            }
            i++;
        }
        if (tokens.Count == 0) throw new FormatException("Formula is empty.");
        return tokens;
    }

    private sealed class Parser(List<Token> tokens, Func<string, decimal?> resolve)
    {
        private int _pos;
        public List<string> References { get; } = [];

        public decimal? ParseAll()
        {
            var v = Expr();
            if (_pos != tokens.Count) throw new FormatException($"Unexpected '{tokens[_pos].Text}' in formula.");
            return v;
        }

        // expr := term (('+'|'-') term)*
        private decimal? Expr()
        {
            var left = Term();
            while (Peek(Kind.Op, "+") || Peek(Kind.Op, "-"))
            {
                var op = tokens[_pos++].Text;
                var right = Term();
                left = left is null || right is null ? null : op == "+" ? left + right : left - right;
            }
            return left;
        }

        // term := factor (('*'|'/') factor)*
        private decimal? Term()
        {
            var left = Factor();
            while (Peek(Kind.Op, "*") || Peek(Kind.Op, "/"))
            {
                var op = tokens[_pos++].Text;
                var right = Factor();
                if (left is null || right is null) { left = null; continue; }
                left = op == "*" ? left * right : left / right; // DivideByZeroException handled by caller
            }
            return left;
        }

        // factor := '-' factor | number | ref | '(' expr ')'
        private decimal? Factor()
        {
            if (_pos >= tokens.Count) throw new FormatException("Formula ends unexpectedly.");
            var t = tokens[_pos++];
            switch (t.Kind)
            {
                case Kind.Op when t.Text == "-":
                    var v = Factor();
                    return v is null ? null : -v;
                case Kind.Number:
                    if (!decimal.TryParse(t.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
                        throw new FormatException($"Invalid number '{t.Text}'.");
                    return n;
                case Kind.Ref:
                    if (!References.Contains(t.Text)) References.Add(t.Text);
                    return resolve(t.Text);
                case Kind.LParen:
                    var inner = Expr();
                    if (_pos >= tokens.Count || tokens[_pos].Kind != Kind.RParen) throw new FormatException("Missing ')' in formula.");
                    _pos++;
                    return inner;
                default:
                    throw new FormatException($"Unexpected '{t.Text}' in formula.");
            }
        }

        private bool Peek(Kind kind, string text)
            => _pos < tokens.Count && tokens[_pos].Kind == kind && tokens[_pos].Text == text;
    }
}
