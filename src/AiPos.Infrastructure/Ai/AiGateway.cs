using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiPos.Application.Common;
using AiPos.Application.Interfaces;
using AiPos.Domain.Entities;
using AiPos.Domain.Enums;
using AiPos.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AiPos.Infrastructure.Ai;

/// <summary>Resolved provider settings for one call.</summary>
public sealed record AiConnection(AiProvider Provider, string Model, string BaseUrl, string ApiKey, bool PlatformDefault);

/// <summary>
/// Talks to the tenant's AI provider. Keys are encrypted at rest (Data Protection), a monthly token quota is enforced
/// and every call is written to AiUsageLogs (AIG-03/04). Tenants without their own key fall back to the platform key
/// in appsettings ("Ai" section), if one is configured.
/// </summary>
public sealed class AiGateway(
    AppDbContext db,
    ICurrentUser me,
    IHttpClientFactory http,
    IDataProtectionProvider protection,
    IConfiguration config,
    ILogger<AiGateway> log) : IAiGateway
{
    public const string ProtectorPurpose = "AiPos.AiApiKey.v1";
    private const int ExcerptLength = 1000;

    public static readonly IReadOnlyDictionary<AiProvider, (string Model, string BaseUrl)> Defaults = new Dictionary<AiProvider, (string, string)>
    {
        [AiProvider.DeepSeek] = ("deepseek-chat", "https://api.deepseek.com"),
        [AiProvider.OpenAI] = ("gpt-4o-mini", "https://api.openai.com/v1"),
        [AiProvider.Anthropic] = ("claude-sonnet-5-5", "https://api.anthropic.com"),
        [AiProvider.AzureOpenAI] = ("", ""),
        [AiProvider.OpenAICompatible] = ("", "")
    };

    public async Task<bool> IsAvailableAsync(CancellationToken ct = default) => await ConnectionAsync(ct) is not null;

    public async Task<AiConnection?> ConnectionAsync(CancellationToken ct)
    {
        var s = await db.TenantAiSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (s is { IsEnabled: false }) return null;

        if (s is { Provider: not AiProvider.None, EncryptedApiKey: not null })
        {
            var key = Unprotect(s.EncryptedApiKey);
            if (key is null) return null;
            var d = Defaults[s.Provider];
            var model = string.IsNullOrWhiteSpace(s.Model) ? d.Model : s.Model!;
            var baseUrl = string.IsNullOrWhiteSpace(s.BaseUrl) ? d.BaseUrl : s.BaseUrl!;
            return string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(baseUrl) ? null : new AiConnection(s.Provider, model, baseUrl.TrimEnd('/'), key, false);
        }

        // Platform default (appsettings "Ai": { "Provider": "DeepSeek", "ApiKey": "...", "Model": "...", "BaseUrl": "..." })
        var section = config.GetSection("Ai");
        if (!Enum.TryParse<AiProvider>(section["Provider"], true, out var provider) || provider == AiProvider.None) return null;
        var apiKey = section["ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        var def = Defaults[provider];
        var m = section["Model"] is { Length: > 0 } cm ? cm : def.Model;
        var u = section["BaseUrl"] is { Length: > 0 } cu ? cu : def.BaseUrl;
        return string.IsNullOrWhiteSpace(m) || string.IsNullOrWhiteSpace(u) ? null : new AiConnection(provider, m, u.TrimEnd('/'), apiKey, true);
    }

    public string Protect(string apiKey) => protection.CreateProtector(ProtectorPurpose).Protect(apiKey);

    private string? Unprotect(string value)
    {
        try { return protection.CreateProtector(ProtectorPurpose).Unprotect(value); }
        catch (Exception ex) { log.LogWarning(ex, "Could not decrypt the tenant AI key. Re-enter it in AI settings."); return null; }
    }

    public async Task<long> TokensThisMonthAsync(CancellationToken ct)
    {
        var start = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return await db.AiUsageLogs.Where(u => u.CreatedAt >= start).SumAsync(u => (long)(u.PromptTokens + u.CompletionTokens), ct);
    }

    public async Task<AiCompletion> CompleteAsync(string feature, string system, IReadOnlyList<AiMessage> messages, bool json, int maxTokens,
        CancellationToken ct = default)
    {
        var conn = await ConnectionAsync(ct) ?? throw new BadRequestException("AI is not set up. An owner can add an API key in AI settings.");

        var quota = await db.TenantAiSettings.AsNoTracking().Select(s => s.MonthlyTokenQuota).FirstOrDefaultAsync(ct);
        if (quota > 0 && await TokensThisMonthAsync(ct) >= quota)
            throw new BadRequestException("This month's AI token limit has been reached. An owner can raise it in AI settings.");

        var sw = Stopwatch.StartNew();
        var usage = new AiUsageLog
        {
            Id = Guid.NewGuid(), UserId = me.UserId, UserName = me.UserName ?? "system", Feature = feature, Provider = conn.Provider, Model = conn.Model,
            PromptExcerpt = Cut(messages.LastOrDefault()?.Content)
        };
        try
        {
            var result = conn.Provider == AiProvider.Anthropic
                ? await AnthropicAsync(conn, system, messages, json, maxTokens, ct)
                : await OpenAiAsync(conn, system, messages, json, maxTokens, ct);
            usage.Success = true;
            usage.PromptTokens = result.PromptTokens;
            usage.CompletionTokens = result.CompletionTokens;
            usage.ResponseExcerpt = Cut(result.Text);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            usage.Success = false;
            usage.Error = Cut(ex.Message, 500);
            Integrations.AiPosMetrics.AiFailures.Add(1);
            log.LogWarning(ex, "AI call failed ({Feature}, {Provider})", feature, conn.Provider);
            throw ex is BadRequestException ? ex : new BadRequestException("The AI service did not answer. Please try again in a moment.");
        }
        finally
        {
            usage.LatencyMs = (int)sw.ElapsedMilliseconds;
            try
            {
                db.AiUsageLogs.Add(usage);
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception ex) { log.LogError(ex, "Could not log AI usage"); db.Entry(usage).State = EntityState.Detached; }
        }
    }

    // ------------------------------------------------------------------ OpenAI, Azure OpenAI, DeepSeek, OpenAI-compatible
    private async Task<AiCompletion> OpenAiAsync(AiConnection c, string system, IReadOnlyList<AiMessage> messages, bool json, int maxTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(new[] { new JsonObject { ["role"] = "system", ["content"] = system } }
                .Concat(messages.Select(m => new JsonObject { ["role"] = m.Role, ["content"] = m.Content })).ToArray<JsonNode?>()),
            ["temperature"] = 0.1,
            ["max_tokens"] = maxTokens
        };
        if (json) body["response_format"] = new JsonObject { ["type"] = "json_object" };

        string url;
        using var req = new HttpRequestMessage(HttpMethod.Post, "");
        if (c.Provider == AiProvider.AzureOpenAI)
        {
            // BaseUrl = https://{resource}.openai.azure.com, Model = deployment name
            url = $"{c.BaseUrl}/openai/deployments/{Uri.EscapeDataString(c.Model)}/chat/completions?api-version=2024-10-21";
            req.Headers.Add("api-key", c.ApiKey);
        }
        else
        {
            body["model"] = c.Model;
            url = $"{c.BaseUrl}/chat/completions";
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.ApiKey);
        }
        req.RequestUri = new Uri(url);
        req.Content = JsonContent.Create(body);

        var doc = await SendAsync(req, ct);
        var root = doc.RootElement;
        var text = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        var u = root.TryGetProperty("usage", out var usage) ? usage : default;
        return new AiCompletion(text, Int(u, "prompt_tokens"), Int(u, "completion_tokens"));
    }

    // ------------------------------------------------------------------ Anthropic Messages API
    private async Task<AiCompletion> AnthropicAsync(AiConnection c, string system, IReadOnlyList<AiMessage> messages, bool json, int maxTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = c.Model,
            ["max_tokens"] = maxTokens,
            ["temperature"] = 0.1,
            ["system"] = json ? system + "\nRespond with a single JSON object only, no other text." : system,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode?)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray())
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{c.BaseUrl}/v1/messages") { Content = JsonContent.Create(body) };
        req.Headers.Add("x-api-key", c.ApiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");

        var doc = await SendAsync(req, ct);
        var root = doc.RootElement;
        var text = string.Concat(root.GetProperty("content").EnumerateArray()
            .Where(b => b.GetProperty("type").GetString() == "text").Select(b => b.GetProperty("text").GetString()));
        var u = root.TryGetProperty("usage", out var usage) ? usage : default;
        return new AiCompletion(text, Int(u, "input_tokens"), Int(u, "output_tokens"));
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        var client = http.CreateClient("ai");
        using var res = await client.SendAsync(req, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var reason = (int)res.StatusCode switch
            {
                401 or 403 => "The AI provider rejected the API key.",
                429 => "The AI provider is busy or the account is out of credit (429).",
                _ => $"The AI provider returned {(int)res.StatusCode}."
            };
            throw new BadRequestException(reason + " " + Cut(raw, 200));
        }
        return JsonDocument.Parse(raw);
    }

    private static int Int(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;

    private static string? Cut(string? s, int max = ExcerptLength) => s is null ? null : s.Length <= max ? s : s[..max] + "…";

    /// <summary>Pulls the first JSON object out of a model reply (some models wrap it in ```json fences).</summary>
    public static JsonDocument? ParseJson(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try { return JsonDocument.Parse(text[start..(end + 1)]); }
        catch (JsonException) { return null; }
    }
}
