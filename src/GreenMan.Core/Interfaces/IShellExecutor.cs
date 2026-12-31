namespace GreenMan.Core.Interfaces;

public record ShellExecutionResult(int ExitCode, string StandardOutput, string StandardError);

public interface IShellExecutor
{
    Task<ShellExecutionResult> ExecuteAsync(
        string command,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);
}
