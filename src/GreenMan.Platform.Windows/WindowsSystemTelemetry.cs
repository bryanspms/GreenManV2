using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Windows;

public sealed class WindowsSystemTelemetry : ISystemTelemetry
{
    private static readonly TimeSpan NvidiaSmiTimeout = TimeSpan.FromSeconds(10);
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<string?>> _runNvidiaSmiAsync;
    private PerformanceCounter? _cpuCounter;

    public WindowsSystemTelemetry(
        Func<IReadOnlyList<string>, CancellationToken, Task<string?>>? runNvidiaSmiAsync = null)
    {
        _runNvidiaSmiAsync = runNvidiaSmiAsync ?? RunNvidiaSmiAsync;
    }

    public string? SelectedGpuId { get; set; }

    public async Task<IReadOnlyList<GpuDeviceInfo>> ListGpusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var output = await _runNvidiaSmiAsync(
            ["--query-gpu=uuid,name", "--format=csv,noheader"],
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(output))
        {
            return Array.Empty<GpuDeviceInfo>();
        }

        var devices = new List<GpuDeviceInfo>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separatorIndex = line.IndexOf(',');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var id = line[..separatorIndex].Trim();
            var name = line[(separatorIndex + 1)..].Trim();
            if (id.Length == 0 || id.Equals("N/A", StringComparison.OrdinalIgnoreCase) || !seenIds.Add(id))
            {
                continue;
            }

            devices.Add(new GpuDeviceInfo(
                id,
                string.IsNullOrWhiteSpace(name) || name.Equals("N/A", StringComparison.OrdinalIgnoreCase)
                    ? "NVIDIA GPU"
                    : name,
                "NVIDIA"));
        }

        return devices;
    }

    public async Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var cpuUsage = await GetCpuUsageAsync(cancellationToken).ConfigureAwait(false);
        var selectedGpuId = SelectedGpuId;
        var devices = await ListGpusAsync(cancellationToken).ConfigureAwait(false);
        var selectedDevice = selectedGpuId is null
            ? devices.FirstOrDefault()
            : devices.FirstOrDefault(device => string.Equals(device.Id, selectedGpuId, StringComparison.OrdinalIgnoreCase));

        double? gpuUsage = null;
        double? gpuTemperature = null;
        string? gpuName = null;
        if (selectedDevice is not null)
        {
            var output = await _runNvidiaSmiAsync(
                [
                    "--id",
                    selectedDevice.Id,
                    "--query-gpu=utilization.gpu,temperature.gpu",
                    "--format=csv,noheader,nounits"
                ],
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            (gpuUsage, gpuTemperature) = ParseGpuMetrics(output);
            gpuName = selectedDevice.Name;
        }

        return new SystemMetricsSnapshot(
            cpuUsage,
            CpuTemperatureC: null,
            gpuUsage,
            gpuTemperature,
            gpuName,
            DateTimeOffset.UtcNow);
    }

    private async Task<double> GetCpuUsageAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                return 0.0;
            }

            // A counter measures since its previous reading, and its first reading is always zero.
            if (_cpuCounter is null)
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _cpuCounter.NextValue();
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            return _cpuCounter.NextValue();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine("Error getting CPU usage: " + ex.Message);
            return 0.0;
        }
    }

    private static (double? Usage, double? Temperature) ParseGpuMetrics(string? output)
    {
        var line = output?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        if (line is null)
        {
            return (null, null);
        }

        var parts = line.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return (null, null);
        }

        double? usage = double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedUsage)
            ? parsedUsage
            : null;
        double? temperature = double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedTemperature)
            ? parsedTemperature
            : null;
        return (usage, temperature);
    }

    private static async Task<string?> RunNvidiaSmiAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            FileName = "nvidia-smi",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return null;
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            return null;
        }

        using var timeoutSource = new CancellationTokenSource(NvidiaSmiTimeout);
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        var outputTask = ReadBoundedAsync(process.StandardOutput, linkedSource.Token);
        var errorTask = ReadBoundedAsync(process.StandardError, linkedSource.Token);
        try
        {
            await process.WaitForExitAsync(linkedSource.Token).ConfigureAwait(false);
            var (output, truncated) = await outputTask.ConfigureAwait(false);
            var (error, _) = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException($"nvidia-smi failed (exit {process.ExitCode}): {error}");
            if (truncated) throw new IOException("nvidia-smi output exceeded the telemetry limit.");
            return output;
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("nvidia-smi timed out.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // The process exited between the HasExited check and Kill.
                }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            try { await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false); }
            catch (OperationCanceledException) when (linkedSource.IsCancellationRequested) { }
        }
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        const int limit = 65536;
        var output = new StringBuilder();
        var buffer = new char[2048];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            var accepted = Math.Min(count, limit - output.Length);
            output.Append(buffer, 0, accepted);
            truncated |= accepted < count;
        }
        return (output.ToString(), truncated);
    }
}
