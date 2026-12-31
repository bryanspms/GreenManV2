using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using Xunit;

namespace GreenMan.Core.Tests;

public class ShellToolExecutorTests
{
    [Fact]
    public async Task PreparesAnExactEscapedPreviewAndAlwaysRequiresApproval()
    {
        var shell = new FakeShell();
        var executor = new ShellToolExecutor(shell, Path.GetTempPath());
        Assert.Contains("fresh shell", Assert.Single(executor.Tools).Description);
        var action = await executor.PrepareAsync(
            new ToolCall("1", "run_shell_command", """{"command":"echo hello\nwhoami","timeout_sec":2}"""), default);

        Assert.True(action.RequiresApproval);
        Assert.Contains(@"echo hello\nwhoami", action.Preview.Target);
        Assert.Contains("Timeout: 2 seconds", action.Preview.Target);
        Assert.Equal(0, shell.Executions);
        var result = (await action.ExecuteAsync(default)).Text;
        Assert.Equal("echo hello\nwhoami", shell.Command);
        Assert.Equal(TimeSpan.FromSeconds(2), shell.Timeout);
        Assert.Contains("Exit code: 7", result);
        Assert.Contains("Standard output (truncated)", result);
        Assert.DoesNotContain("private-value", result);
        Assert.DoesNotContain("person@example.com", result);
        Assert.DoesNotContain("multi word value", result);
        Assert.DoesNotContain("unclosed-key-data", result);
        Assert.DoesNotContain("sample-api-value", result);
        Assert.Contains("[REDACTED", result);
    }

    [Theory]
    [InlineData("""{"command":"echo ok","timeout_sec":0}""")]
    [InlineData("""{"command":"echo ok","timeout_sec":121}""")]
    [InlineData("""{"command":"echo ok","extra":true}""")]
    [InlineData("""{"command":""}""")]
    public async Task RejectsInvalidArguments(string arguments)
    {
        var executor = new ShellToolExecutor(new FakeShell(), Path.GetTempPath());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            executor.PrepareAsync(new ToolCall("1", "run_shell_command", arguments), default));
    }

    private sealed class FakeShell : IShellExecutor
    {
        public int Executions { get; private set; }
        public string? Command { get; private set; }
        public TimeSpan? Timeout { get; private set; }
        public Task<ShellExecutionResult> ExecuteAsync(string command, string? workingDirectory = null,
            TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            Executions++;
            Command = command;
            Timeout = timeout;
            return Task.FromResult(new ShellExecutionResult(7, "password=private-value\nOPENAI_API_KEY=sample-api-value", "person@example.com\nsecret=\"multi word value\"\n-----BEGIN PRIVATE KEY-----\nunclosed-key-data", true));
        }
    }
}
