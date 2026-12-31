using System.Diagnostics;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Linux;

public sealed class LinuxSystemTelemetry : ISystemTelemetry
{
    public async Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var cpuUsage = await GetCpuUsageAsync(cancellationToken).ConfigureAwait(false);
        var cpuTemperature = await GetCpuTemperatureAsync(cancellationToken).ConfigureAwait(false);
        var (gpuUsage, gpuTemperature, gpuName) = await GetGpuMetricsAsync(cancellationToken).ConfigureAwait(false);

        return new SystemMetricsSnapshot(
            cpuUsage,
            cpuTemperature,
            gpuUsage,
            gpuTemperature,
            gpuName,
            DateTimeOffset.UtcNow);
    }

    private static async Task<double> GetCpuUsageAsync(CancellationToken cancellationToken)
    {
        try
        {
            var procStat = await File.ReadAllTextAsync("/proc/stat", cancellationToken).ConfigureAwait(false);
            var cpuLine = procStat.Split('\n').FirstOrDefault(l => l.StartsWith("cpu "));
            if (cpuLine is not null)
            {
                var parts = cpuLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 5)
                {
                    var user = Convert.ToInt64(parts[1]);
                    var nice = Convert.ToInt64(parts[2]);
                    var system = Convert.ToInt64(parts[3]);
                    var idle = Convert.ToInt64(parts[4]);
                    var total = user + nice + system + idle;
                    var busy = total - idle;
                    return total > 0 ? (busy * 100.0) / total : 0.0;
                }
            }

            return 0.0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error getting CPU usage: " + ex.Message);
            return 0.0;
        }
    }

    private static async Task<double?> GetCpuTemperatureAsync(CancellationToken cancellationToken)
    {
        try
        {
            const string zoneDir = "/sys/class/thermal";
            if (!Directory.Exists(zoneDir))
            {
                return null;
            }

            foreach (var zone in Directory.GetDirectories(zoneDir))
            {
                var tempFile = Path.Combine(zone, "temp");
                if (File.Exists(tempFile))
                {
                    var temp = await File.ReadAllTextAsync(tempFile, cancellationToken).ConfigureAwait(false);
                    if (double.TryParse(temp.Trim(), out var milliCelsius))
                    {
                        return milliCelsius / 1000.0;
                    }
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error getting CPU temperature: " + ex.Message);
            return null;
        }
    }

    private static async Task<(double? Usage, double? Temperature, string? Name)> GetGpuMetricsAsync(CancellationToken cancellationToken)
    {
        var nvidia = await GetGpuMetricsFromNvidiaSmiAsync(cancellationToken).ConfigureAwait(false);
        if (nvidia.Usage.HasValue || nvidia.Temperature.HasValue)
        {
            return nvidia;
        }

        return await GetGpuMetricsFromDrmHwmonAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(double? Usage, double? Temperature, string? Name)> GetGpuMetricsFromNvidiaSmiAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,utilization.gpu,temperature.gpu --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (process is null)
            {
                return (null, null, null);
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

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
            Debug.WriteLine("Error running nvidia-smi: " + ex.Message);
            return (null, null, null);
        }
    }

    private static async Task<(double? Usage, double? Temperature, string? Name)> GetGpuMetricsFromDrmHwmonAsync(CancellationToken cancellationToken)
    {
        try
        {
            const string drmPath = "/sys/class/drm";
            if (!Directory.Exists(drmPath))
            {
                return (null, null, null);
            }

            foreach (var card in Directory.GetDirectories(drmPath, "card*"))
            {
                double? usage = null;
                double? temp = null;
                string? name = Path.GetFileName(card);

                var busyFile = Path.Combine(card, "device", "gpu_busy_percent");
                if (File.Exists(busyFile))
                {
                    var text = await File.ReadAllTextAsync(busyFile, cancellationToken).ConfigureAwait(false);
                    if (double.TryParse(text.Trim(), out var u))
                    {
                        usage = u;
                    }
                }

                var hwmonRoot = Path.Combine(card, "device", "hwmon");
                if (Directory.Exists(hwmonRoot))
                {
                    foreach (var hwmonDir in Directory.GetDirectories(hwmonRoot))
                    {
                        var tempFile = Path.Combine(hwmonDir, "temp1_input");
                        if (File.Exists(tempFile))
                        {
                            var text = await File.ReadAllTextAsync(tempFile, cancellationToken).ConfigureAwait(false);
                            if (double.TryParse(text.Trim(), out var milliCelsius))
                            {
                                temp = milliCelsius / 1000.0;
                                break;
                            }
                        }
                    }
                }

                if (usage.HasValue || temp.HasValue)
                {
                    return (usage, temp, name);
                }
            }

            return (null, null, null);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Error getting GPU metrics from drm/hwmon: " + ex.Message);
            return (null, null, null);
        }
    }
}