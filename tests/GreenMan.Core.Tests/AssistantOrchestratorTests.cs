using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using Xunit;

namespace GreenMan.Core.Tests;

public class AssistantOrchestratorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApprovalControlsExecutionAndReturnsResultToModel(bool approve)
    {
        var provider = new FakeProvider();
        provider.Responses.Enqueue(new ToolCallCompletion(null, [new ToolCall("1", "write_file", "{}")], "test", TimeSpan.Zero));
        provider.Responses.Enqueue(new ToolCallCompletion("done", [], "test", TimeSpan.Zero));
        var executor = new FakeExecutor();
        var orchestrator = Create(provider, executor);
        ToolApproval? shown = null;

        var result = await orchestrator.RunAsync(new LlmRequest("local:test", [new ChatMessage("user", "write")]),
            (preview, _) => { shown = preview; return Task.FromResult(approve); });

        Assert.Equal("done", result);
        Assert.Equal("file.txt", shown?.Target);
        Assert.Equal(approve ? 1 : 0, executor.Executions);
        var history = provider.Requests[1].Messages;
        Assert.Equal("1", history[^1].ToolCallId);
        Assert.Contains(approve ? "success" : "rejected", history[^1].Content);
    }

    [Fact]
    public async Task ReportsToolFailuresToTheModel()
    {
        var provider = new FakeProvider();
        provider.Responses.Enqueue(new ToolCallCompletion(null, [new ToolCall("1", "unknown", "{}")], "test", TimeSpan.Zero));
        provider.Responses.Enqueue(new ToolCallCompletion("done", [], "test", TimeSpan.Zero));
        var executor = new ShellToolExecutor(new ShellExecutor(), Path.GetTempPath());
        var router = new ProviderRouter();
        router.Register(ProviderKind.Local, provider);

        var result = await new AssistantOrchestrator(router, executor).RunAsync(
            new LlmRequest("local:test", []), (_, _) => Task.FromResult(true));

        Assert.Equal("done", result);
        Assert.Contains("Tool failed: Unknown tool", provider.Requests[1].Messages[^1].Content);
    }

    [Fact]
    public async Task BoundsCallsEvenWhenProviderReturnsManyAtOnce()
    {
        var provider = new FakeProvider();
        provider.Responses.Enqueue(new ToolCallCompletion(null,
            Enumerable.Range(0, 20).Select(i => new ToolCall(i.ToString(), "write_file", "{}")).ToArray(), "test", TimeSpan.Zero));
        provider.Responses.Enqueue(new ToolCallCompletion("done", [], "test", TimeSpan.Zero));
        var executor = new FakeExecutor();

        await Create(provider, executor).RunAsync(new LlmRequest("local:test", []), (_, _) => Task.FromResult(true));

        Assert.Equal(AssistantOrchestrator.MaxToolCalls, executor.Executions);
        Assert.Equal(20, provider.Requests[1].Messages.Count(m => m.Role == "tool"));
        Assert.Contains("limit reached", provider.Requests[1].Messages[^1].Content);
    }

    [Fact]
    public async Task CancellationWhileWaitingForApprovalDoesNotExecute()
    {
        var provider = new FakeProvider();
        provider.Responses.Enqueue(new ToolCallCompletion(null, [new ToolCall("1", "write_file", "{}")], "test", TimeSpan.Zero));
        var executor = new FakeExecutor();
        using var source = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(provider, executor).RunAsync(
            new LlmRequest("local:test", []),
            (_, _) => { source.Cancel(); return Task.FromResult(true); }, cancellationToken: source.Token));
        Assert.Equal(0, executor.Executions);
    }

    private static AssistantOrchestrator Create(FakeProvider provider, FakeExecutor executor)
    {
        var router = new ProviderRouter();
        router.Register(ProviderKind.Local, provider);
        return new AssistantOrchestrator(router, executor);
    }

    private sealed class FakeExecutor : IAssistantToolExecutor
    {
        public int Executions { get; private set; }
        public IReadOnlyList<ToolSpec> Tools => [];
        public Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken) =>
            Task.FromResult(new PreparedToolAction(new ToolApproval(call.Name, "file.txt", "diff"), true,
                _ => { Executions++; return Task.FromResult<ToolExecutionResult>("success"); }));
    }

    private sealed class FakeProvider : ILlmProvider
    {
        public ProviderKind Kind => ProviderKind.Local;
        public Queue<ToolCallCompletion> Responses { get; } = new();
        public List<LlmRequest> Requests { get; } = [];
        public Task<ToolCallCompletion> CompleteWithToolsAsync(
            LlmRequest request, IReadOnlyList<ToolSpec>? tools = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(request with { Messages = request.Messages.ToArray() });
            return Task.FromResult(Responses.Dequeue());
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
