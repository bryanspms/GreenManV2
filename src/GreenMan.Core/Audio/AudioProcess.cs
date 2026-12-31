using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace GreenMan.Core.Audio;

public static class AudioProcess
{
    public static string? FindExecutable(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (System.IO.Path.IsPathFullyQualified(name) || name.Contains(System.IO.Path.DirectorySeparatorChar) ||
            name.Contains(System.IO.Path.AltDirectorySeparatorChar))
            return System.IO.File.Exists(name) ? System.IO.Path.GetFullPath(name) : null;
        var extensions = OperatingSystem.IsWindows() ? new[] { "", ".exe" } : [""];
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var extension in extensions)
            {
                var candidate = System.IO.Path.Combine(folder, name + extension);
                if (System.IO.File.Exists(candidate)) return System.IO.Path.GetFullPath(candidate);
            }
        return null;
    }

    public static async Task RunAsync(string executable, IEnumerable<string> arguments, string? standardInput,
        TimeSpan timeout, CancellationToken cancellationToken, Action? onStarted = null)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = standardInput is not null,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = startInfo };
        cancellationToken.ThrowIfCancellationRequested();
        try { if (!process.Start()) throw new IOException($"Could not start {executable}."); }
        catch (Win32Exception ex) { throw new IOException($"Could not start {executable}: {ex.Message}", ex); }
        using var duration = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, duration.Token);
        var stdout = ReadBoundedAsync(process.StandardOutput);
        var stderr = ReadBoundedAsync(process.StandardError);
        try
        {
            onStarted?.Invoke();
            if (standardInput is not null)
            {
                await process.StandardInput.WriteAsync(standardInput.AsMemory(), linked.Token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            var error = await stderr.ConfigureAwait(false);
            await stdout.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException($"{System.IO.Path.GetFileName(executable)} failed (exit {process.ExitCode}): {error}");
        }
        catch (OperationCanceledException) when (duration.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{System.IO.Path.GetFileName(executable)} timed out.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        }
    }

    public static async Task<string> ReadBoundedAsync(StreamReader reader)
    {
        var text = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            if (text.Length < 8192) text.Append(buffer, 0, Math.Min(count, 8192 - text.Length));
        return text.ToString();
    }
}
