using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using System.Text.Json;

namespace GreenMan.Core.Orchestration;

public sealed record ToolApproval(string ToolName, string Target, string? Diff);

public sealed record ToolExecutionResult(string Text, ChatImage? Image = null)
{
    public static implicit operator ToolExecutionResult(string text) => new(text);
}

public sealed record PreparedToolAction(
    ToolApproval Preview,
    bool RequiresApproval,
    Func<CancellationToken, Task<ToolExecutionResult>> ExecuteAsync,
    Func<CancellationToken, Task<PreparedToolAction>>? AfterApproval = null);

public interface IAssistantToolExecutor
{
    IReadOnlyList<ToolSpec> Tools { get; }
    Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken);
}

public sealed class AssistantOrchestrator(ProviderRouter router, IAssistantToolExecutor executor)
{
    public const int MaxToolCalls = 8;
    public const int MaxToolResultCharacters = 32768;

    public async Task<string> RunAsync(
        LlmRequest request,
        Func<ToolApproval, CancellationToken, Task<bool>> requestApproval,
        Func<string, Task>? onActivity = null,
        Func<int, ToolCall, ToolApproval, string, CancellationToken, Task>? recordApproved = null,
        Func<ChatStreamUpdate, Task>? onModelUpdate = null,
        Func<ToolCallCompletion, Task>? onFinal = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(requestApproval);
        if (!router.TrySplit(request.Model, out var kind, out var model) ||
            !router.TryResolveProvider(request.Model, out var provider))
            throw new InvalidOperationException($"No provider is available for model '{request.Model}'.");
        var providerRequest = request with { Model = model, Kind = kind };
        var history = request.Messages.ToList();
        var executed = 0;
        var turns = 0;
        while (turns++ <= MaxToolCalls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (onActivity is not null)
                await onActivity("Waiting for the model...").ConfigureAwait(false);
            var completion = await provider.CompleteWithToolsStreamingAsync(
                providerRequest with { Messages = history }, executor.Tools,
                update => onModelUpdate?.Invoke(update) ?? Task.CompletedTask, cancellationToken).ConfigureAwait(false);
            if (completion.ToolCalls.Count == 0)
            {
                if (onFinal is not null) await onFinal(completion).ConfigureAwait(false);
                return completion.Content ?? string.Empty;
            }

            if (onActivity is not null && onModelUpdate is null && !string.IsNullOrWhiteSpace(completion.Content))
                await onActivity($"Model: {completion.Content}").ConfigureAwait(false);
            if (completion.ToolCalls.Any(call => string.IsNullOrWhiteSpace(call.Id)) ||
                completion.ToolCalls.Select(call => call.Id).Distinct(StringComparer.Ordinal).Count() != completion.ToolCalls.Count)
                throw new InvalidDataException("The provider returned missing or duplicate tool call IDs.");

            history.Add(new ChatMessage("assistant", completion.Content ?? string.Empty,
                ToolCalls: completion.ToolCalls, Thinking: completion.Thinking));
            var images = new List<ChatImage>();
            foreach (var call in completion.ToolCalls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string result;
                if (executed >= MaxToolCalls)
                {
                    result = "Tool call limit reached; no further actions were executed.";
                }
                else
                {
                    executed++;
                    ToolApproval? approved = null;
                    if (onActivity is not null)
                        await onActivity($"Preparing {call.Name}...").ConfigureAwait(false);
                    try
                    {
                        var action = await executor.PrepareAsync(call, cancellationToken).ConfigureAwait(false);
                        var preparations = 0;
                        while (true)
                        {
                            if (action.RequiresApproval && !await requestApproval(action.Preview, cancellationToken).ConfigureAwait(false))
                            {
                                result = "The user rejected this action; it was not executed.";
                                break;
                            }
                            cancellationToken.ThrowIfCancellationRequested();
                            if (action.AfterApproval is not null)
                            {
                                if (!action.RequiresApproval || ++preparations > 2)
                                    throw new InvalidOperationException("Invalid tool preparation sequence.");
                                action = await action.AfterApproval(cancellationToken).ConfigureAwait(false);
                                continue;
                            }
                            if (action.RequiresApproval)
                                approved = action.Preview;
                            if (onActivity is not null)
                                await onActivity($"Running {call.Name}...").ConfigureAwait(false);
                            var execution = await action.ExecuteAsync(cancellationToken).ConfigureAwait(false);
                            cancellationToken.ThrowIfCancellationRequested();
                            result = execution.Text;
                            if (execution.Image is not null)
                                images.Add(execution.Image);
                            if (result.Length > MaxToolResultCharacters)
                                result = result[..MaxToolResultCharacters] + "\n[Tool result truncated]";
                            break;
                        }
                    }
                    catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or HttpRequestException or
                                               UnauthorizedAccessException or TimeoutException or InvalidOperationException)
                    {
                        result = $"Tool failed: {ex.Message}";
                    }
                    if (approved is not null && recordApproved is not null)
                    {
                        try
                        {
                            await recordApproved(executed, call, approved, result, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
                        {
                            result += $"\n[Recording failed: {ex.Message}]";
                        }
                    }
                }
                if (onActivity is not null)
                    await onActivity($"Tool {call.Name} result:\n{result}").ConfigureAwait(false);
                history.Add(new ChatMessage("tool", result, ToolCallId: call.Id, ToolName: call.Name));
            }
            if (images.Count > 0)
                history.Add(new ChatMessage("user", "The image captured by the tool is attached for analysis.", Images: images));
        }
        throw new InvalidOperationException("The assistant exceeded the maximum number of tool-call turns.");
    }
}
