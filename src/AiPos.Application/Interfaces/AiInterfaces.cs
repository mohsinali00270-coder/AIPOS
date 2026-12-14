namespace AiPos.Application.Interfaces;

public sealed record AiMessage(string Role, string Content);   // role: user | assistant

public sealed record AiCompletion(string Text, int PromptTokens, int CompletionTokens);

/// <summary>
/// Single entry point to the tenant's AI provider (OpenAI, Azure OpenAI, DeepSeek, Anthropic or any OpenAI-compatible API).
/// Enforces the monthly token quota and logs every call (AIG-01/03/04).
/// </summary>
public interface IAiGateway
{
    Task<bool> IsAvailableAsync(CancellationToken ct = default);

    Task<AiCompletion> CompleteAsync(string feature, string system, IReadOnlyList<AiMessage> messages, bool json, int maxTokens,
        CancellationToken ct = default);
}
