using System.ComponentModel;
using System.Diagnostics;

namespace GreenMan.Core.Audio;

public static class ProcessOutput
{
    /// <summary>Runs a device listing command and returns all of its standard output.</summary>
    public static async Task<string> ReadAsync(string executable, IEnumerable<string> arguments,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = startInfo };
        try { if (!process.Start()) throw new IOException($"Could not start {executable}."); }
        catch (Win32Exception ex) { throw new IOException($"Could not start {executable}: {ex.Message}", ex); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var stdout = process.StandardOutput.ReadToEndAsync(limit.Token);
        var stderr = AudioProcess.ReadBoundedAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException($"{Path.GetFileName(executable)} failed (exit {process.ExitCode}): {await stderr.ConfigureAwait(false)}");
            return output;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{Path.GetFileName(executable)} timed out.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
    }
}
