using GreenMan.Core.Models;

namespace GreenMan.Core.Orchestration;

public sealed class CompositeToolExecutor : IAssistantToolExecutor
{
    private readonly Dictionary<string, IAssistantToolExecutor> _executors = new(StringComparer.Ordinal);

    public CompositeToolExecutor(params IAssistantToolExecutor[] executors)
    {
        var tools = new List<ToolSpec>();
        foreach (var executor in executors)
        {
            foreach (var tool in executor.Tools)
            {
                if (!_executors.TryAdd(tool.Name, executor))
                    throw new ArgumentException($"Duplicate tool name '{tool.Name}'.", nameof(executors));
                tools.Add(tool);
            }
        }
        Tools = tools;
    }

    public IReadOnlyList<ToolSpec> Tools { get; }
    public Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken) =>
        _executors.TryGetValue(call.Name, out var executor)
            ? executor.PrepareAsync(call, cancellationToken)
            : throw new InvalidOperationException($"Unknown tool '{call.Name}'.");
}
