namespace GreenMan.Core.Interfaces;

public record ShellExecutionResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool StandardOutputTruncated = false,
    bool StandardErrorTruncated = false);

public interface IShellExecutor
{
    Task<ShellExecutionResult> ExecuteAsync(
        string command,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);
}
