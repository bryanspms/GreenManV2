using System.Diagnostics;
using System.Text;
using GreenMan.Core.Interfaces;

namespace GreenMan.Core.Orchestration;

/// <summary>Executes an already-approved command with bounded runtime and captured output.</summary>
public sealed class ShellExecutor : IShellExecutor
{
    public const int MaxOutputCharacters = 65536;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(2);

    public async Task<ShellExecutionResult> ExecuteAsync(
        string command,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var duration = timeout ?? DefaultTimeout;
        if (duration <= TimeSpan.Zero || duration > MaxTimeout)
            throw new ArgumentOutOfRangeException(nameof(timeout), $"Timeout must be positive and no longer than {MaxTimeout}.");

        var startInfo = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe"
                : OperatingSystem.IsLinux() ? "/bin/bash"
                : throw new PlatformNotSupportedException("Shell execution supports Linux and Windows."),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (workingDirectory is not null)
            startInfo.WorkingDirectory = Path.GetFullPath(workingDirectory);
        if (OperatingSystem.IsWindows())
        {
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("/c");
        }
        else
        {
            startInfo.ArgumentList.Add("-c");
        }
        startInfo.ArgumentList.Add(command);

        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("The shell process could not be started.");
        using var timeoutSource = new CancellationTokenSource(duration);
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        var stdout = ReadBoundedAsync(process.StandardOutput, linkedSource.Token);
        var stderr = ReadBoundedAsync(process.StandardError, linkedSource.Token);
        try
        {
            await process.WaitForExitAsync(linkedSource.Token).ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            var error = await stderr.ConfigureAwait(false);
            return new ShellExecutionResult(process.ExitCode, output.Text, error.Text, output.Truncated, error.Truncated);
        }
        catch (OperationCanceledException) when (linkedSource.IsCancellationRequested)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The process exited while cancellation was being handled.
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linkedSource.IsCancellationRequested)
            {
            }
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"Command exceeded its {duration.TotalSeconds:g} second timeout.");
        }
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(
        StreamReader reader, CancellationToken cancellationToken)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            var available = MaxOutputCharacters - result.Length;
            result.Append(buffer, 0, Math.Min(available, count));
            truncated |= count > available;
        }
        return (result.ToString(), truncated);
    }
}
