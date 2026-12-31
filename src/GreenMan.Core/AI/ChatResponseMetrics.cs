using GreenMan.Core.Interfaces;

namespace GreenMan.Core.AI;

/// <summary>
/// Represents metrics collected from an LLM response.
/// </summary>
public record ChatResponseMetrics(
    TimeSpan ElapsedTime,
    TimeSpan TimeToFirstToken,
    int PromptTokens,
    int CompletionTokens,
    ProviderKind ProviderType,
    string ModelName,
    string Content = "",
    double? TokensPerSecond = null,
    bool IsTokenRateEstimated = false
);
