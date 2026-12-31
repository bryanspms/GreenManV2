namespace GreenMan.Core.Models;

/// <summary>
/// Describes a tool exposed to the model in a function/tool-calling request.
/// </summary>
/// <param name="Name">Tool name the model may call.</param>
/// <param name="Description">Human/model-readable purpose of the tool.</param>
/// <param name="ParametersJsonSchema">JSON Schema (as JSON text) describing the tool's parameters.</param>
public sealed record ToolSpec(string Name, string Description, string ParametersJsonSchema);

/// <summary>
/// A single function call the model asked for.
/// </summary>
/// <param name="Id">Provider-assigned call id, used to correlate tool results.</param>
/// <param name="Name">Tool name to invoke.</param>
/// <param name="ArgumentsJson">Call arguments as a JSON object string.</param>
public sealed record ToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>
/// Result of a tool-capable chat completion.
/// </summary>
/// <param name="Content">Text content of the assistant message, if any.</param>
/// <param name="ToolCalls">Function calls the model requested, if any.</param>
/// <param name="Model">Model that produced the response.</param>
/// <param name="Elapsed">End-to-end request elapsed time.</param>
public sealed record ToolCallCompletion(
    string? Content,
    IReadOnlyList<ToolCall> ToolCalls,
    string Model,
    TimeSpan Elapsed,
    string? Thinking = null,
    double? TokensPerSecond = null,
    bool IsTokenRateEstimated = false);