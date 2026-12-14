using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Pos;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AiPos.Infrastructure.Reporting;

/// <summary>
/// Runs <see cref="QuerySpec"/>s against the semantic catalog. Generated SQL uses only whitelisted expressions and
/// parameters; it is read-only, tenant- and store-scoped, permission-checked, time-limited (15 s) and row-limited (1,000).
/// </summary>
public sealed partial class ReportEngine(
    AppDbContext db,
    ICurrentUser me,
    IStoreAccess storeAccess,
    IPermissionService permissions,
    ICustomFieldService fields)
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 1000;
    private const int TimeoutSeconds = 15;

    [GeneratedRegex("^[a-z][a-z0-9_]{1,39}$")]
    private static partial Regex FieldKey();

    public static readonly string[] Presets = ["today", "yesterday", "last7days", "last30days", "last90days", "thisWeek", "lastWeek", "thisMonth", "lastMonth", "thisYear", "lastYear", "all"];

    private sealed record Resolved(DatasetDef Def, List<DimDef> Dims, List<MeasureDef> Measures);

    // ================================================================== model for the UI builder and the AI prompt
    public async Task<IReadOnlyList<SemanticDatasetDto>> ModelAsync(CancellationToken ct)
    {
        var list = new List<SemanticDatasetDto>();
        var canCost = await HasAsync(Perms.ProductsViewCost, ct);
        var canPersonal = await HasAsync("Customers.View", ct);
        foreach (var def in SemanticCatalog.Datasets)
        {
            if (!await HasAsync(def.Permission, ct)) continue;
            var r = await ResolveAsync(def, ct);
            list.Add(new SemanticDatasetDto(def.Key, def.Label, def.Description, def.DateColumn is not null,
                r.Dims.Where(d => canPersonal || !d.Personal).Select(d => new SemanticFieldDto(d.Key, d.Label, d.Format, d.Personal, false)).ToList(),
                r.Measures.Where(m => canCost || !m.NeedsCost).Select(m => new SemanticFieldDto(m.Key, m.Label, m.Format, false, m.NeedsCost)).ToList()));
        }
        return list;
    }

    // ================================================================== run
    public async Task<ReportResultDto> RunAsync(QuerySpec spec, string? title, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var def = SemanticCatalog.Find(spec.Dataset) ?? throw new BadRequestException($"Unknown dataset '{spec.Dataset}'. Use: {string.Join(", ", SemanticCatalog.Datasets.Select(d => d.Key))}.");
        if (!await HasAsync(def.Permission, ct)) throw new ForbiddenException($"You need {def.Permission} for {def.Label}.");

        var resolved = await ResolveAsync(def, ct);
        var canCost = await HasAsync(Perms.ProductsViewCost, ct);
        var canPersonal = await HasAsync("Customers.View", ct);

        var dims = (spec.Dimensions ?? []).Distinct().Select(k => resolved.Dims.FirstOrDefault(d => d.Key == k)
            ?? throw new BadRequestException($"'{k}' is not a grouping of {def.Label}.")).ToList();
        if (dims.Count > 3) throw new BadRequestException("Group by at most 3 fields.");
        var measures = spec.Measures.Distinct().Select(k => resolved.Measures.FirstOrDefault(m => m.Key == k)
            ?? throw new BadRequestException($"'{k}' is not a measure of {def.Label}.")).ToList();
        if (measures.Count > 8) throw new BadRequestException("At most 8 measures.");
        if (!canCost && measures.Any(m => m.NeedsCost)) throw new ForbiddenException("Cost, profit and margin need Products.ViewCost.");
        if (!canPersonal && dims.Any(d => d.Personal)) throw new ForbiddenException("Customer names need Customers.View.");
        foreach (var h in spec.Having ?? [])
            if (resolved.Measures.FirstOrDefault(m => m.Key == h.Field) is { NeedsCost: true } && !canCost)
                throw new ForbiddenException("Filtering on cost, profit or margin needs Products.ViewCost.");
        foreach (var f in spec.Filters ?? [])
            if (resolved.Dims.FirstOrDefault(d => d.Key == f.Field) is { Personal: true } && !canPersonal)
                throw new ForbiddenException("Filtering by customer needs Customers.View.");

        // ---- period (tenant local dates)
        var (offset, tzName) = await TenantOffsetAsync(ct);
        DateOnly? from = null, to = null;
        if (def.DateColumn is not null) (from, to) = ResolveRange(spec.TimeRange, offset);
        var stores = await ScopeStoresAsync(spec.StoreIds, ct);
        var limit = Math.Clamp(spec.Limit ?? DefaultLimit, 1, MaxLimit);

        // ---- main query (+1 row to detect truncation)
        var rows = await QueryAsync(resolved, dims, measures, spec, from, to, offset, stores, limit + 1, totalsOnly: false, ct);
        var truncated = rows.Count > limit;
        if (truncated) rows = rows.Take(limit).ToList();

        var totals = new Dictionary<string, object?>();
        var totalRow = dims.Count == 0 ? rows.FirstOrDefault() : (await QueryAsync(resolved, dims, measures, spec, from, to, offset, stores, 1, totalsOnly: true, ct)).FirstOrDefault();
        for (var i = 0; i < measures.Count; i++) totals[measures[i].Key] = totalRow?[i];

        var columns = dims.Select(d => new ReportColumnDto(d.Key, d.Label, "dimension", d.Format))
            .Concat(measures.Select(m => new ReportColumnDto(m.Key, m.Label, "measure", m.Format))).ToList();

        // ---- comparison with an earlier period
        if (!string.IsNullOrWhiteSpace(spec.Compare))
        {
            if (from is null || to is null) throw new BadRequestException("Comparison needs a time period.");
            if (dims.Any(d => SemanticCatalog.DateLikeDims.Contains(d.Key)))
                throw new BadRequestException("Comparison works with non-date groupings (store, item, hour...). Remove the date grouping.");
            var (pf, pt) = spec.Compare switch
            {
                "previousPeriod" => (from.Value.AddDays(-(to.Value.DayNumber - from.Value.DayNumber + 1)), from.Value.AddDays(-1)),
                "lastYear" => (from.Value.AddYears(-1), to.Value.AddYears(-1)),
                _ => throw new BadRequestException("Compare must be previousPeriod or lastYear.")
            };
            var prevRows = await QueryAsync(resolved, dims, measures, spec with { Having = null }, pf, pt, offset, stores, MaxLimit, totalsOnly: false, ct);
            var prevTotals = dims.Count == 0 ? prevRows.FirstOrDefault()
                : (await QueryAsync(resolved, dims, measures, spec, pf, pt, offset, stores, 1, totalsOnly: true, ct)).FirstOrDefault();
            var byKey = prevRows.GroupBy(r => Key(r, dims.Count)).ToDictionary(g => g.Key, g => g.First());

            var compared = measures.Take(3).ToList();
            rows = rows.Select(r =>
            {
                byKey.TryGetValue(Key(r, dims.Count), out var prev);
                var extra = compared.SelectMany((m, i) =>
                {
                    var now = ToDecimal(r[dims.Count + i]);
                    var before = prev is null ? (decimal?)null : ToDecimal(prev[dims.Count + i]);
                    return new object?[] { before, Change(now, before) };
                });
                return r.Concat(extra).ToArray();
            }).ToList();
            for (var i = 0; i < compared.Count; i++)
            {
                columns.Add(new ReportColumnDto($"{compared[i].Key}_prev", $"{compared[i].Label} ({(spec.Compare == "lastYear" ? "last year" : "previous")})", "compare", compared[i].Format));
                columns.Add(new ReportColumnDto($"{compared[i].Key}_change", $"{compared[i].Label} change %", "compare", "percent"));
                var prevTotal = ToDecimal(prevTotals?[i]);
                totals[$"{compared[i].Key}_prev"] = prevTotal;
                totals[$"{compared[i].Key}_change"] = Change(ToDecimal(totals[compared[i].Key]), prevTotal);
            }
        }

        rows = rows.Select(r => Format(r, columns)).ToList();
        var chart = SuggestChart(dims, measures, rows.Count);
        var explain = Explain(def, dims, measures, spec, from, to, tzName, stores, limit, truncated);
        return new ReportResultDto(title ?? DefaultTitle(def, dims, measures, from, to), columns, rows, totals, spec, chart, explain, truncated,
            (int)sw.ElapsedMilliseconds, from, to);
    }

    // ================================================================== SQL generation
    private async Task<List<object?[]>> QueryAsync(Resolved r, List<DimDef> dims, List<MeasureDef> measures, QuerySpec spec,
        DateOnly? from, DateOnly? to, int offsetMinutes, IReadOnlyList<Guid>? stores, int take, bool totalsOnly, CancellationToken ct)
    {
        var def = r.Def;
        var ps = new List<SqlParameter>
        {
            new("@tenantId", SqlDbType.UniqueIdentifier) { Value = me.TenantId ?? Guid.Empty },
            new("@tzOffset", SqlDbType.Int) { Value = offsetMinutes }
        };
        string P(object value)
        {
            var name = $"@p{ps.Count}";
            ps.Add(new SqlParameter(name, value));
            return name;
        }

        var where = new List<string> { def.Where };
        if (def.DateColumn is not null && from is DateOnly f && to is DateOnly t)
        {
            var fromUtc = f.ToDateTime(TimeOnly.MinValue).AddMinutes(-offsetMinutes);
            var toUtc = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddMinutes(-offsetMinutes);
            where.Add($"{def.DateColumn} >= {P(fromUtc)} AND {def.DateColumn} < {P(toUtc)}");
        }
        if (stores is not null)
            where.Add(stores.Count == 0 ? "1 = 0" : $"{def.StoreColumn} IN ({string.Join(", ", stores.Select(s => P(s)))})");

        foreach (var filter in spec.Filters ?? [])
        {
            var dim = r.Dims.FirstOrDefault(d => d.Key == filter.Field) ?? throw new BadRequestException($"Cannot filter by '{filter.Field}'.");
            where.Add(Condition(dim.Sql, dim.Format, filter, P, isMeasure: false));
        }

        var groupDims = totalsOnly ? new List<DimDef>() : dims;
        var select = groupDims.Select((d, i) => $"{d.Sql} AS [d{i}]").Concat(measures.Select((m, i) => $"{m.Sql} AS [m{i}]"));
        var sql = $"SELECT {string.Join(", ", select)}\n{def.From}\n" +
                  (def.DateColumn is null ? "" : $"CROSS APPLY (SELECT DATEADD(minute, @tzOffset, {def.DateColumn}) AS LocalAt) lt\n") +
                  $"WHERE {string.Join("\n  AND ", where.Select(w => $"({w})"))}";

        if (groupDims.Count > 0) sql += $"\nGROUP BY {string.Join(", ", groupDims.Select(d => d.Sql))}";

        var having = (spec.Having ?? []).Select(h =>
        {
            var m = r.Measures.FirstOrDefault(x => x.Key == h.Field) ?? throw new BadRequestException($"Cannot filter on measure '{h.Field}'.");
            return Condition(m.Sql, "number", h, P, isMeasure: true);
        }).ToList();
        if (having.Count > 0 && groupDims.Count > 0) sql += $"\nHAVING {string.Join(" AND ", having)}";

        if (groupDims.Count > 0)
        {
            sql += $"\nORDER BY {OrderBy(spec, groupDims, measures)}\nOFFSET 0 ROWS FETCH NEXT {take} ROWS ONLY";
        }

        return await ExecuteAsync(sql, ps, ct);
    }

    private static string Condition(string expr, string format, FilterSpec f, Func<object, string> p, bool isMeasure)
    {
        var values = new List<string>();
        if (f.Values is { Count: > 0 }) values.AddRange(f.Values);
        else if (f.Value is not null) values.Add(f.Value);
        string V(int i) => values.Count > i ? p(Typed(values[i], isMeasure ? "number" : format)) : throw new BadRequestException($"A value is needed for '{f.Field}'.");
        return f.Op switch
        {
            "eq" => $"{expr} = {V(0)}",
            "neq" => $"({expr} <> {V(0)} OR {expr} IS NULL)",
            "in" when values.Count > 0 => $"{expr} IN ({string.Join(", ", values.Select((_, i) => V(i)))})",
            "notIn" when values.Count > 0 => $"({expr} NOT IN ({string.Join(", ", values.Select((_, i) => V(i)))}) OR {expr} IS NULL)",
            "contains" when !isMeasure => $"{expr} LIKE {p("%" + Escape(values.FirstOrDefault() ?? "") + "%")} ESCAPE '\\'",
            "gt" => $"{expr} > {V(0)}",
            "gte" => $"{expr} >= {V(0)}",
            "lt" => $"{expr} < {V(0)}",
            "lte" => $"{expr} <= {V(0)}",
            "between" => $"{expr} BETWEEN {V(0)} AND {V(1)}",
            _ => throw new BadRequestException($"Operator '{f.Op}' is not supported for '{f.Field}'.")
        };
    }

    private static object Typed(string value, string format) => format switch
    {
        "number" or "money" or "percent" when decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => d,
        "number" or "money" or "percent" => throw new BadRequestException($"'{value}' is not a number."),
        "date" or "month" when DateOnly.TryParse(value, CultureInfo.InvariantCulture, out var dt) => dt.ToDateTime(TimeOnly.MinValue),
        "month" when DateOnly.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) => m.ToDateTime(TimeOnly.MinValue),
        _ => value
    };

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    private static string OrderBy(QuerySpec spec, List<DimDef> dims, List<MeasureDef> measures)
    {
        var parts = new List<string>();
        foreach (var s in spec.Sort ?? [])
        {
            var di = dims.FindIndex(d => d.Key == s.By);
            var mi = measures.FindIndex(m => m.Key == s.By);
            if (di < 0 && mi < 0) throw new BadRequestException($"Sort by '{s.By}' must be one of the chosen groupings or measures.");
            parts.Add($"{(di >= 0 ? $"[d{di}]" : $"[m{mi}]")} {(s.Desc ? "DESC" : "ASC")}");
        }
        if (parts.Count == 0)
        {
            var timeLike = dims[0].Key is "date" or "week" or "month" or "year" or "hour" or "weekday";
            parts.Add(timeLike ? "[d0] ASC" : "[m0] DESC");
        }
        // Stable paging: every grouping last
        parts.AddRange(dims.Select((_, i) => $"[d{i}] ASC").Where(x => !parts.Any(p => p.StartsWith(x.Split(' ')[0], StringComparison.Ordinal))));
        return string.Join(", ", parts);
    }

    private async Task<List<object?[]>> ExecuteAsync(string sql, List<SqlParameter> ps, CancellationToken ct)
    {
        var conn = db.Database.GetDbConnection();
        var opened = false;
        if (conn.State != ConnectionState.Open) { await conn.OpenAsync(ct); opened = true; }
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = TimeoutSeconds;
            if (db.Database.CurrentTransaction is { } tx) cmd.Transaction = tx.GetDbTransaction();
            foreach (var p in ps) cmd.Parameters.Add(p);

            var rows = new List<object?[]>();
            await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
            while (await reader.ReadAsync(ct))
            {
                var row = new object?[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++) row[i] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }
        catch (SqlException ex) when (ex.Number == -2)
        {
            throw new BadRequestException("The report took too long. Choose a shorter period or add filters.");
        }
        finally
        {
            if (opened) await conn.CloseAsync();
        }
    }

    // ================================================================== helpers
    private async Task<Resolved> ResolveAsync(DatasetDef def, CancellationToken ct)
    {
        var dims = new List<DimDef>(def.Dims);
        if (def.DateColumn is not null) dims.InsertRange(0, SemanticCatalog.DateDims);

        // Custom fields become groupings too (AIR-08): "cf.product.season"
        foreach (var (entity, alias) in def.CustomFieldAliases)
        {
            foreach (var (field, _) in await fields.GetFormFieldsAsync(entity, ct))
            {
                if (!field.IsFilterable || !FieldKey().IsMatch(field.Key)) continue;
                if (field.Type is FieldType.MultiSelect or FieldType.LongText or FieldType.File or FieldType.Phone or FieldType.Email) continue;
                var numeric = field.Type is FieldType.Number or FieldType.Decimal or FieldType.Currency or FieldType.Rating or FieldType.Calculated;
                dims.Add(new DimDef($"cf.{entity.ToString().ToLowerInvariant()}.{field.Key}", $"{entity} · {field.Label}",
                    numeric ? $"TRY_CAST(JSON_VALUE({alias}.CustomFields, '$.{field.Key}') AS decimal(18,4))" : $"JSON_VALUE({alias}.CustomFields, '$.{field.Key}')",
                    numeric ? "number" : field.Type == FieldType.Date ? "date" : "text"));
            }
        }
        return new Resolved(def, dims, def.Measures.ToList());
    }

    private async Task<IReadOnlyList<Guid>?> ScopeStoresAsync(List<Guid>? requested, CancellationToken ct)
    {
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        if (requested is not { Count: > 0 }) return allowed;
        if (allowed is not null && requested.Any(s => !allowed.Contains(s))) throw new ForbiddenException("You do not have access to one of the stores.");
        return requested;
    }

    public async Task<(int OffsetMinutes, string Zone)> TenantOffsetAsync(CancellationToken ct)
    {
        var zone = await db.Tenants.Where(t => t.Id == me.TenantId).Select(t => t.TimeZone).FirstOrDefaultAsync(ct) ?? "UTC";
        var tz = ShiftService.FindZone(zone);
        return ((int)tz.GetUtcOffset(DateTime.UtcNow).TotalMinutes, zone);
    }

    public static DateOnly LocalToday(int offsetMinutes) => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(offsetMinutes));

    /// <summary>Turns a preset or From/To into inclusive local dates. Default: last 30 days.</summary>
    public static (DateOnly? From, DateOnly? To) ResolveRange(TimeRangeSpec? range, int offsetMinutes)
    {
        var today = LocalToday(offsetMinutes);
        if (range?.From is DateOnly f)
        {
            var t = range.To ?? today;
            if (t < f) throw new BadRequestException("The end date is before the start date.");
            if (t.DayNumber - f.DayNumber > 3660) throw new BadRequestException("Choose a period of at most 10 years.");
            return (f, t);
        }
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);
        return (range?.Preset ?? "last30days") switch
        {
            "today" => (today, today),
            "yesterday" => (today.AddDays(-1), today.AddDays(-1)),
            "last7days" => (today.AddDays(-6), today),
            "last30days" => (today.AddDays(-29), today),
            "last90days" => (today.AddDays(-89), today),
            "thisWeek" => (monday, today),
            "lastWeek" => (monday.AddDays(-7), monday.AddDays(-1)),
            "thisMonth" => (firstOfMonth, today),
            "lastMonth" => (firstOfMonth.AddMonths(-1), firstOfMonth.AddDays(-1)),
            "thisYear" => (new DateOnly(today.Year, 1, 1), today),
            "lastYear" => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
            "all" => (new DateOnly(2000, 1, 1), today),
            var other => throw new BadRequestException($"Unknown period '{other}'. Use: {string.Join(", ", Presets)}.")
        };
    }

    private async Task<bool> HasAsync(string permission, CancellationToken ct)
        => me.UserId is Guid uid ? await permissions.HasPermissionAsync(uid, permission, ct) : me.TenantId is not null; // system jobs

    private static string Key(object?[] row, int dimCount) => string.Join("\u001f", row.Take(dimCount).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)));

    public static decimal? ToDecimal(object? v) => v switch
    {
        null => null,
        decimal d => d,
        int i => i,
        long l => l,
        double db => (decimal)db,
        _ => decimal.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var p) ? p : null
    };

    private static decimal? Change(decimal? now, decimal? before)
        => now is null || before is null or 0 ? null : Math.Round((now.Value - before.Value) / Math.Abs(before.Value) * 100, 1);

    private static object?[] Format(object?[] row, List<ReportColumnDto> columns)
    {
        var result = new object?[row.Length];
        for (var i = 0; i < row.Length; i++)
        {
            var format = i < columns.Count ? columns[i].Format : "text";
            result[i] = row[i] switch
            {
                DateTime dt when format == "month" => dt.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                decimal d => Math.Round(d, format is "number" ? 3 : 2),
                double d => Math.Round((decimal)d, 2),
                string s when columns[i].Key == "weekday" && s.Length > 2 => s[2..],
                var v => v
            };
        }
        return result;
    }

    private static ChartSuggestionDto SuggestChart(List<DimDef> dims, List<MeasureDef> measures, int rows)
    {
        var y = measures.Where(m => m.Format != "percent").Take(2).Select(m => m.Key).DefaultIfEmpty(measures[0].Key).ToList();
        if (dims.Count == 0) return new ChartSuggestionDto("kpi", null, measures.Select(m => m.Key).ToList());
        var x = dims[0].Key;
        if (x is "date" or "week" or "month" or "year" or "hour") return new ChartSuggestionDto("line", x, y);
        if (dims.Count == 1 && rows <= 6 && x is "method" or "refundMethod" or "status" or "stockStatus" or "category" && measures[0].Format != "percent")
            return new ChartSuggestionDto("pie", x, [measures[0].Key]);
        return rows <= 25 ? new ChartSuggestionDto("bar", x, y) : new ChartSuggestionDto("table", x, y);
    }

    private static string DefaultTitle(DatasetDef def, List<DimDef> dims, List<MeasureDef> measures, DateOnly? from, DateOnly? to)
    {
        var title = string.Join(", ", measures.Select(m => m.Label));
        if (dims.Count > 0) title += " by " + string.Join(" and ", dims.Select(d => d.Label.ToLowerInvariant()));
        if (from is not null) title += $" ({Period(from, to)})";
        return title;
    }

    public static string Period(DateOnly? from, DateOnly? to)
        => from == to ? $"{from:dd MMM yyyy}" : $"{from:dd MMM yyyy} – {to:dd MMM yyyy}";

    /// <summary>"How I got this" (AIR-05): plain description of exactly what was queried.</summary>
    private static List<string> Explain(DatasetDef def, List<DimDef> dims, List<MeasureDef> measures, QuerySpec spec,
        DateOnly? from, DateOnly? to, string zone, IReadOnlyList<Guid>? stores, int limit, bool truncated)
    {
        var lines = new List<string>
        {
            $"Data: {def.Label}.",
            $"Measures: {string.Join(", ", measures.Select(m => m.Label))}."
        };
        if (dims.Count > 0) lines.Add($"Grouped by: {string.Join(", ", dims.Select(d => d.Label))}.");
        if (from is not null) lines.Add($"Period: {Period(from, to)} ({zone} time).");
        foreach (var f in spec.Filters ?? []) lines.Add($"Filter: {f.Field} {f.Op} {f.Value ?? string.Join(", ", f.Values ?? [])}.");
        foreach (var h in spec.Having ?? []) lines.Add($"Only rows where {h.Field} {h.Op} {h.Value}.");
        lines.Add(stores is null ? "Stores: all." : $"Stores: {stores.Count} you can access.");
        if (!string.IsNullOrWhiteSpace(spec.Compare)) lines.Add($"Compared with {(spec.Compare == "lastYear" ? "the same period last year" : "the previous period of the same length")}.");
        if (truncated) lines.Add($"Showing the first {limit} rows.");
        lines.Add("Read-only query on approved data; your permissions and store access were applied.");
        return lines;
    }
}
