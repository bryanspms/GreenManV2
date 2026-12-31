using System.Diagnostics;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Windows;

public sealed class WindowsSystemTelemetry : ISystemTelemetry
{
    public async Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var cpuUsage = GetCpuUsage();
        var (gpuUsage, gpuTemperature, gpuName) = await GetGpuMetricsAsync(cancellationToken).ConfigureAwait(false);

        return new SystemMetricsSnapshot(
            cpuUsage,
            CpuTemperatureC: null,
            gpuUsage,
            gpuTemperature,
            gpuName,
            DateTimeOffset.UtcNow);
    }

    private static double GetCpuUsage()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                return 0.0;
            }

            using var counter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
            return counter.NextValue();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error getting CPU usage: " + ex.Message);
            return 0.0;
        }
    }

    private static async Task<(double? Usage, double? Temperature, string? Name)> GetGpuMetricsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var output = await ExecuteCommandAsync(
                "nvidia-smi",
                "--query-gpu=name,utilization.gpu,temperature.gpu --format=csv,noheader,nounits",
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(output) || output.Contains("--"))
            {
                return (null, null, null);
            }

            var firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (firstLine is null)
            {
                return (null, null, null);
            }

            var parts = firstLine.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 3)
            {
                return (null, null, null);
            }

            string? name = string.IsNullOrWhiteSpace(parts[0]) ? null : parts[0];
            double? usage = double.TryParse(parts[1], out var u) ? u : null;
            double? temp = double.TryParse(parts[2], out var t) ? t : null;
            return (usage, temp, name);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error getting GPU data: " + ex.Message);
            return (null, null, null);
        }
    }

    private static async Task<string> ExecuteCommandAsync(string command, string arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        return process.ExitCode == 0 ? output : string.Empty;
    }
}