using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AiPos.Application.Common;
using AiPos.Application.DTOs;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using AiPos.Infrastructure.Reporting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Ai;

/// <summary>
/// Natural-language questions (7.4). The model never writes SQL: it returns a JSON QuerySpec that the
/// <see cref="ReportEngine"/> validates against the semantic catalog and the user's permissions, then runs.
/// </summary>
public sealed class AiQueryService(
    AppDbContext db,
    ICurrentUser me,
    AiGateway ai,
    ReportEngine engine,
    IStoreAccess storeAccess,
    ILogger<AiQueryService> log)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<AiAnswerDto> AskAsync(AiQuestionRequest r, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var userId = me.UserId ?? throw new ForbiddenException("Sign in to ask questions.");
        var conversationId = r.ConversationId ?? Guid.NewGuid();
        var language = r.Language is "ur" ? "ur" : DetectUrdu(r.Question) ? "ur" : "en";
        var entry = new AiQueryLog
        {
            Id = Guid.NewGuid(), UserId = userId, UserName = me.UserName ?? "", ConversationId = conversationId,
            Question = r.Question.Trim(), Language = language
        };
        var tokens = 0;

        try
        {
            if (r.StoreId is Guid sid) await storeAccess.EnsureCanAccessAsync(sid, ct);
            var model = await engine.ModelAsync(ct);
            if (model.Count == 0) throw new ForbiddenException("You do not have access to any report data.");

            var system = await SystemPromptAsync(model, r.StoreId, ct);
            var messages = await HistoryAsync(conversationId, userId, ct);
            messages.Add(new AiMessage("user", entry.Question));

            // 1) question -> spec (one repair attempt if the spec does not validate)
            ReportResultDto? result = null;
            string? title = null;
            for (var attempt = 0; attempt < 2 && result is null; attempt++)
            {
                var reply = await ai.CompleteAsync("nl-query", system, messages, json: true, maxTokens: 900, ct);
                tokens += reply.PromptTokens + reply.CompletionTokens;
                using var doc = AiGateway.ParseJson(reply.Text);
                if (doc is null)
                {
                    if (attempt == 0) { Repair(messages, reply.Text, "Your reply was not valid JSON."); continue; }
                    return await FinishAsync(entry, AiQueryStatus.Failed, error: "The AI reply could not be read. Please rephrase.", sw: sw, tokens: tokens, ct: ct);
                }
                var root = doc.RootElement;
                var action = root.TryGetProperty("action", out var a) ? a.GetString() : null;

                if (action == "clarify")
                {
                    entry.Clarification = Str(root, "question") ?? "Could you say a bit more about what you need?";
                    return await FinishAsync(entry, AiQueryStatus.Clarify, sw: sw, tokens: tokens, ct: ct);
                }
                if (action == "unsupported")
                {
                    entry.Clarification = Str(root, "reason") ?? "I can only answer questions about your sales, stock, purchases and shifts.";
                    return await FinishAsync(entry, AiQueryStatus.Unsupported, sw: sw, tokens: tokens, ct: ct);
                }

                QuerySpec? spec = null;
                try { spec = root.TryGetProperty("spec", out var s) ? s.Deserialize<QuerySpec>(Json) : null; }
                catch (JsonException ex) { if (attempt == 0) { Repair(messages, reply.Text, "The spec had a wrong shape: " + ex.Message); continue; } }
                if (spec is null || spec.Measures is not { Count: > 0 })
                {
                    if (attempt == 0) { Repair(messages, reply.Text, "Return action=query with a spec that has a dataset and at least one measure."); continue; }
                    return await FinishAsync(entry, AiQueryStatus.Failed, error: "I could not turn that into a report. Please rephrase.", sw: sw, tokens: tokens, ct: ct);
                }

                // The store picked in the UI always wins over anything the model chose.
                if (r.StoreId is Guid store) spec = spec with { StoreIds = [store] };
                title = Str(root, "title");
                try
                {
                    result = await engine.RunAsync(spec, title, ct);
                    entry.SpecJson = JsonSerializer.Serialize(spec, Json);
                }
                catch (BadRequestException ex) when (attempt == 0)
                {
                    Repair(messages, reply.Text, "The server rejected the spec: " + ex.Message + " Fix it using only the listed keys.");
                }
            }
            if (result is null)
                return await FinishAsync(entry, AiQueryStatus.Failed, error: "I could not build a valid report for that. Try naming the measure and period.", sw: sw, tokens: tokens, ct: ct);

            // 2) result -> short summary (personal data masked unless the tenant allowed it, AIG-02)
            entry.Title = result.Title;
            entry.RowCount = result.Rows.Count;
            var (summary, summaryTokens) = await SummarizeAsync(entry.Question, result, language, ct);
            tokens += summaryTokens;
            entry.Summary = summary;
            var answer = await FinishAsync(entry, AiQueryStatus.Answered, sw: sw, tokens: tokens, ct: ct);
            return answer with { Result = result };
        }
        catch (ForbiddenException ex)
        {
            return await FinishAsync(entry, AiQueryStatus.Unsupported, error: ex.Message, sw: sw, tokens: tokens, ct: ct);
        }
        catch (BadRequestException ex)
        {
            return await FinishAsync(entry, AiQueryStatus.Failed, error: ex.Message, sw: sw, tokens: tokens, ct: ct);
        }
    }

    // ------------------------------------------------------------------ prompt
    private async Task<string> SystemPromptAsync(IReadOnlyList<SemanticDatasetDto> model, Guid? storeId, CancellationToken ct)
    {
        var (offset, zone) = await engine.TenantOffsetAsync(ct);
        var today = ReportEngine.LocalToday(offset);
        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == me.TenantId).Select(t => new { t.Name, t.CurrencyCode }).FirstOrDefaultAsync(ct);
        var allowed = await storeAccess.GetAllowedStoreIdsAsync(ct);
        var stores = await db.Stores.AsNoTracking().Where(s => allowed == null || allowed.Contains(s.Id)).OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name }).Take(50).ToListAsync(ct);
        var categories = await db.Categories.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).Select(c => c.Name).Take(80).ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine($"You turn questions about a retail shop's data into a JSON report spec. Shop: {tenant?.Name}. Currency: {tenant?.CurrencyCode ?? "PKR"}.");
        sb.AppendLine($"Today is {today:yyyy-MM-dd} ({today.DayOfWeek}), time zone {zone}. Weeks start on Monday.");
        sb.AppendLine("Questions may be in English, Urdu or Roman Urdu (e.g. 'kal ki sale', 'is mahine ka munafa').");
        sb.AppendLine();
        sb.AppendLine("Reply with ONE JSON object, one of:");
        sb.AppendLine("""{"action":"query","title":"short title","spec":{"dataset":"sales","measures":["netSales"],"dimensions":["date"],"filters":[{"field":"category","op":"eq","value":"Dairy"}],"having":[{"field":"netSales","op":"gt","value":"1000"}],"timeRange":{"preset":"last7days"},"storeIds":["<store id>"],"sort":[{"by":"netSales","desc":true}],"limit":10,"compare":"previousPeriod"}}""");
        sb.AppendLine("""{"action":"clarify","question":"one short question"}""");
        sb.AppendLine("""{"action":"unsupported","reason":"short reason"}""");
        sb.AppendLine();
        sb.AppendLine("Rules:");
        sb.AppendLine("- Use ONLY the dataset, measure and dimension keys listed below. Never write SQL.");
        sb.AppendLine($"- timeRange: preset one of {string.Join(", ", ReportEngine.Presets)}; or from/to as yyyy-MM-dd. Default last30days. Omit for datasets without a period (stock, forecast).");
        sb.AppendLine("- filter ops: eq, neq, in (values), notIn (values), contains, gt, gte, lt, lte, between (values: [a,b]). Filters use dimension keys; having uses measure keys.");
        sb.AppendLine("- 'top N' / 'best' = sort desc by the measure + limit N. 'worst'/'lowest' = sort asc.");
        sb.AppendLine("- compare (previousPeriod | lastYear) only when asked to compare, and never together with date, week, month or year dimensions.");
        sb.AppendLine("- At most 3 dimensions and 8 measures. Only add storeIds if the user names a store.");
        sb.AppendLine("- Ask to clarify only when the question cannot be answered sensibly; otherwise make a reasonable choice.");
        sb.AppendLine("- Anything that is not a question about this shop's data (or asks to change data) is unsupported.");
        sb.AppendLine();
        sb.AppendLine("Stores: " + string.Join("; ", stores.Select(s => $"{s.Name} = {s.Id}")));
        if (categories.Count > 0) sb.AppendLine("Categories: " + string.Join(", ", categories));
        sb.AppendLine();
        sb.AppendLine("Datasets:");
        foreach (var d in model)
        {
            var def = SemanticCatalog.Find(d.Key)!;
            sb.AppendLine($"## {d.Key}: {d.Description}");
            sb.AppendLine("measures: " + string.Join(", ", d.Measures.Select(m =>
            {
                var desc = def.Measures.FirstOrDefault(x => x.Key == m.Key)?.Description;
                return desc is null ? $"{m.Key} ({m.Label})" : $"{m.Key} ({m.Label}: {desc})";
            })));
            sb.AppendLine("dimensions: " + string.Join(", ", d.Dimensions.Select(x => $"{x.Key} ({x.Label})")));
        }
        return sb.ToString();
    }

    /// <summary>Follow-ups like "and last month?" use the last 3 turns of the same conversation.</summary>
    private async Task<List<AiMessage>> HistoryAsync(Guid conversationId, Guid userId, CancellationToken ct)
    {
        var turns = await db.AiQueryLogs.AsNoTracking().Where(q => q.ConversationId == conversationId && q.UserId == userId)
            .OrderByDescending(q => q.CreatedAt).Take(3).ToListAsync(ct);
        var list = new List<AiMessage>();
        foreach (var t in turns.AsEnumerable().Reverse())
        {
            list.Add(new AiMessage("user", t.Question));
            list.Add(new AiMessage("assistant", t.Status switch
            {
                AiQueryStatus.Answered => $$"""{"action":"query","title":{{JsonSerializer.Serialize(t.Title)}},"spec":{{t.SpecJson}}}""",
                AiQueryStatus.Clarify => $$"""{"action":"clarify","question":{{JsonSerializer.Serialize(t.Clarification)}}}""",
                _ => $$"""{"action":"unsupported","reason":{{JsonSerializer.Serialize(t.Clarification ?? t.Error ?? "")}}}"""
            }));
        }
        return list;
    }

    private static void Repair(List<AiMessage> messages, string reply, string problem)
    {
        messages.Add(new AiMessage("assistant", reply.Length > 2000 ? reply[..2000] : reply));
        messages.Add(new AiMessage("user", problem + " Reply again with one corrected JSON object."));
    }

    // ------------------------------------------------------------------ summary
    private async Task<(string Summary, int Tokens)> SummarizeAsync(string question, ReportResultDto result, string language, CancellationToken ct)
    {
        var fallback = PlainSummary(result);
        if (result.Rows.Count == 0) return (language == "ur" ? "اس مدت میں کوئی ڈیٹا نہیں ملا۔" : "No data was found for that period.", 0);

        var allowPersonal = await db.TenantAiSettings.AsNoTracking().Select(s => s.AllowPersonalData).FirstOrDefaultAsync(ct);
        var data = ReportExporter.ToText(allowPersonal ? result : Mask(result), 25);
        var system = "You explain shop reports to a busy owner. Write 2-4 short sentences: the headline number, the most important pattern, " +
                     "and one practical suggestion if the data clearly supports one. Use only the numbers given. No markdown, no greetings. " +
                     (language == "ur" ? "Write in simple Urdu (Urdu script)." : "Write in simple English.");
        try
        {
            var reply = await ai.CompleteAsync("nl-summary", system, [new AiMessage("user", $"Question: {question}\n\nReport:\n{data}")], json: false, maxTokens: 300, ct);
            var text = reply.Text.Trim();
            return (string.IsNullOrWhiteSpace(text) ? fallback : text, reply.PromptTokens + reply.CompletionTokens);
        }
        catch (BadRequestException ex)
        {
            log.LogInformation("AI summary skipped: {Reason}", ex.Message);
            return (fallback, 0);
        }
    }

    /// <summary>Replaces personal columns (customer names) with "Customer 1", "Customer 2"... before sending to the AI.</summary>
    public static ReportResultDto Mask(ReportResultDto r)
    {
        var personal = r.Columns.Select((c, i) => (c, i)).Where(x => x.c.Key is "customer" or "phone").Select(x => x.i).ToList();
        if (personal.Count == 0) return r;
        var aliases = new Dictionary<string, string>();
        var rows = r.Rows.Select(row =>
        {
            var copy = (object?[])row.Clone();
            foreach (var i in personal)
            {
                var v = Convert.ToString(copy[i], CultureInfo.InvariantCulture) ?? "";
                if (v is "" or "Walk-in") continue;
                if (!aliases.TryGetValue(v, out var alias)) aliases[v] = alias = $"Customer {aliases.Count + 1}";
                copy[i] = alias;
            }
            return copy;
        }).ToList();
        return r with { Rows = rows };
    }

    public static string PlainSummary(ReportResultDto r)
    {
        var totals = r.Columns.Where(c => c.Kind == "measure" && r.Totals.TryGetValue(c.Key, out var v) && v is not null)
            .Take(3).Select(c => $"{c.Label}: {ReportExporter.Display(r.Totals[c.Key], c.Format)}").ToList();
        var top = r.Rows.Count > 0 && r.Columns.Count > 1 && r.Columns[0].Kind == "dimension"
            ? $" Top: {r.Rows[0][0]} ({r.Columns.Where(c => c.Kind == "measure").Select(c => ReportExporter.Display(r.Rows[0][r.Columns.ToList().IndexOf(c)], c.Format)).FirstOrDefault()})."
            : "";
        return $"{r.Title}. {string.Join(", ", totals)}.{top}";
    }

    private async Task<AiAnswerDto> FinishAsync(AiQueryLog entry, AiQueryStatus status, Stopwatch sw, int tokens, CancellationToken ct, string? error = null)
    {
        entry.Status = status;
        entry.Error = error;
        entry.TotalTokens = tokens;
        entry.LatencyMs = (int)sw.ElapsedMilliseconds;
        db.AiQueryLogs.Add(entry);
        await db.SaveChangesAsync(ct);
        return new AiAnswerDto(entry.Id, entry.ConversationId, status, entry.Clarification, entry.Title, entry.Summary, null, error);
    }

    // ------------------------------------------------------------------ history, feedback, settings, usage
    public async Task<IReadOnlyList<AiHistoryItemDto>> HistoryListAsync(Guid? conversationId, int take, CancellationToken ct)
    {
        var q = db.AiQueryLogs.AsNoTracking().Where(x => x.UserId == me.UserId);
        if (conversationId is Guid c) q = q.Where(x => x.ConversationId == c);
        return await q.OrderByDescending(x => x.CreatedAt).Take(Math.Clamp(take, 1, 200))
            .Select(x => new AiHistoryItemDto(x.Id, x.ConversationId, x.CreatedAt, x.Question, x.Status, x.Title, x.Summary, x.RowCount, x.Helpful))
            .ToListAsync(ct);
    }

    /// <summary>Re-runs a past answer's spec on fresh data (no AI call).</summary>
    public async Task<ReportResultDto> RerunAsync(Guid id, CancellationToken ct)
    {
        var q = await db.AiQueryLogs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.UserId == me.UserId, ct) ?? throw new NotFoundException("Question", id);
        if (q.SpecJson is null) throw new BadRequestException("That question has no report to run.");
        return await engine.RunAsync(JsonSerializer.Deserialize<QuerySpec>(q.SpecJson, Json)!, q.Title, ct);
    }

    public async Task<QuerySpec> SpecOfAsync(Guid id, CancellationToken ct)
    {
        var json = await db.AiQueryLogs.AsNoTracking().Where(x => x.Id == id && x.UserId == me.UserId).Select(x => x.SpecJson).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Question", id);
        return JsonSerializer.Deserialize<QuerySpec>(json, Json)!;
    }

    public async Task FeedbackAsync(Guid id, AiFeedbackRequest r, CancellationToken ct)
    {
        var q = await db.AiQueryLogs.FirstOrDefaultAsync(x => x.Id == id && x.UserId == me.UserId, ct) ?? throw new NotFoundException("Question", id);
        q.Helpful = r.Helpful;
        q.FeedbackComment = r.Comment;
        await db.SaveChangesAsync(ct);
    }

    public async Task<AiSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        var s = await db.TenantAiSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        var conn = await ai.ConnectionAsync(ct);
        return s is null
            ? new AiSettingsDto(true, conn?.Provider ?? AiProvider.None, conn?.Model, null, false, 0, false, "08:00", conn?.PlatformDefault ?? false)
            : new AiSettingsDto(s.IsEnabled, s.Provider, s.Model, s.BaseUrl, s.EncryptedApiKey is not null, s.MonthlyTokenQuota, s.AllowPersonalData,
                s.BriefingTime, conn?.PlatformDefault ?? false);
    }

    public async Task<AiSettingsDto> SaveSettingsAsync(SaveAiSettingsRequest r, CancellationToken ct)
    {
        if (r.Provider is AiProvider.AzureOpenAI or AiProvider.OpenAICompatible && string.IsNullOrWhiteSpace(r.BaseUrl))
            throw new BadRequestException("This provider needs a base URL.");
        if (r.Provider is AiProvider.AzureOpenAI && string.IsNullOrWhiteSpace(r.Model))
            throw new BadRequestException("For Azure OpenAI, enter the deployment name as the model.");
        if (r.BaseUrl is { Length: > 0 } && !r.BaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new BadRequestException("The base URL must use https.");

        var s = await db.TenantAiSettings.FirstOrDefaultAsync(ct);
        if (s is null) db.TenantAiSettings.Add(s = new AiSettings { Id = Guid.NewGuid() });
        s.IsEnabled = r.IsEnabled;
        s.Provider = r.Provider;
        s.Model = string.IsNullOrWhiteSpace(r.Model) ? null : r.Model.Trim();
        s.BaseUrl = string.IsNullOrWhiteSpace(r.BaseUrl) ? null : r.BaseUrl.Trim();
        s.MonthlyTokenQuota = r.MonthlyTokenQuota;
        s.AllowPersonalData = r.AllowPersonalData;
        s.BriefingTime = r.BriefingTime;
        if (r.ApiKey is not null) s.EncryptedApiKey = r.ApiKey.Length == 0 ? null : ai.Protect(r.ApiKey.Trim());
        await db.SaveChangesAsync(ct);
        return await GetSettingsAsync(ct);
    }

    public async Task<string> TestAsync(CancellationToken ct)
    {
        var reply = await ai.CompleteAsync("test", "Reply with the single word OK.", [new AiMessage("user", "Test")], json: false, maxTokens: 5, ct);
        return reply.Text.Trim();
    }

    public async Task<AiUsageDto> UsageAsync(int? year, int? month, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var start = new DateTime(year ?? now.Year, month ?? now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1);
        var rows = await db.AiUsageLogs.AsNoTracking().Where(u => u.CreatedAt >= start && u.CreatedAt < end)
            .GroupBy(u => u.Feature)
            .Select(g => new { g.Key, Calls = g.Count(), Failures = g.Count(u => !u.Success), Tokens = g.Sum(u => (long)(u.PromptTokens + u.CompletionTokens)) })
            .ToListAsync(ct);
        var quota = await db.TenantAiSettings.AsNoTracking().Select(s => s.MonthlyTokenQuota).FirstOrDefaultAsync(ct);
        return new AiUsageDto(start.ToString("yyyy-MM"), rows.Sum(x => x.Tokens), quota, rows.Sum(x => x.Calls), rows.Sum(x => x.Failures),
            rows.OrderByDescending(x => x.Tokens).Select(x => new AiUsageByFeatureDto(x.Key, x.Calls, x.Tokens)).ToList());
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool DetectUrdu(string s) => s.Any(ch => ch is >= '؀' and <= 'ۿ');
}
