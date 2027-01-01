using GreenMan.Core.Models;
using GreenMan.Core.AI;
namespace GreenMan.Core.Interfaces;

public enum ProviderKind { Local, Cloud }

public record ChatImage(string MediaType, string Base64Data);

public record ChatMessage(
    string Role,
    string Content,
    IReadOnlyList<ChatImage>? Images = null,
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string? ToolCallId = null,
    string? ToolName = null,
    string? Thinking = null);

public enum ChatStreamKind
{
    Content,
    Thinking,
    // Signals a tool call preceding text; its full details are returned with the completion.
    ToolCall
}
public record ChatStreamUpdate(ChatStreamKind Kind, string Text);

public record LlmRequest(
    string Model,
    IReadOnlyList<ChatMessage> Messages,
    ProviderKind Kind = ProviderKind.Local);

public record LlmResponse(
    string Content,
    string Model,
    ProviderKind Kind,
    TimeSpan Elapsed);


public interface ILlmProvider
{
    ProviderKind Kind { get; }
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default);
    Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
    Task<ToolCallCompletion> CompleteWithToolsAsync(
        LlmRequest request, IReadOnlyList<ToolSpec>? tools = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This provider does not support tool calls.");
    async Task<ToolCallCompletion> CompleteWithToolsStreamingAsync(
        LlmRequest request, IReadOnlyList<ToolSpec> tools, Func<ChatStreamUpdate, Task> onUpdate,
        CancellationToken cancellationToken = default)
    {
        var result = await CompleteWithToolsAsync(request, tools, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(result.Content))
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, result.Content)).ConfigureAwait(false);
        else if (result.ToolCalls.Count > 0)
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.ToolCall, string.Empty)).ConfigureAwait(false);
        return result;
    }
    async Task<ChatResponseMetrics> CompleteStreamingAsync(
        LlmRequest request, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken = default)
    {
        var result = await CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(result.Content))
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, result.Content)).ConfigureAwait(false);
        return result;
    }
}
