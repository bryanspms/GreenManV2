using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Linux;

public sealed class LinuxSystemTelemetry(
    string drmPath = "/sys/class/drm",
    string nvidiaExecutable = "nvidia-smi",
    string procStatPath = "/proc/stat",
    string sysClassPath = "/sys/class") : ISystemTelemetry
{
    private sealed record DrmGpu(GpuDeviceInfo Info, string Path, string? PciAddress);

    private (long Total, long Idle)? _previousCpuTimes;
    private double _cpuUsage;

    public string? SelectedGpuId { get; set; }

    public async Task<IReadOnlyList<GpuDeviceInfo>> ListGpusAsync(CancellationToken cancellationToken = default) =>
        (await GetDrmGpusAsync(cancellationToken).ConfigureAwait(false)).Select(gpu => gpu.Info).ToArray();

    public async Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var selectedGpuId = SelectedGpuId;
        var cpuUsage = await GetCpuUsageAsync(cancellationToken).ConfigureAwait(false);
        var cpuTemperature = await GetCpuTemperatureAsync(cancellationToken).ConfigureAwait(false);
        var (gpuUsage, gpuTemperature, gpuName) = await GetGpuMetricsAsync(selectedGpuId, cancellationToken).ConfigureAwait(false);

        return new SystemMetricsSnapshot(
            cpuUsage,
            cpuTemperature,
            gpuUsage,
            gpuTemperature,
            gpuName,
            DateTimeOffset.UtcNow);
    }

    /// <summary>Load since the previous sample; the first call takes two samples a short time apart.</summary>
    private async Task<double> GetCpuUsageAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_previousCpuTimes is null)
            {
                _previousCpuTimes = await ReadCpuTimesAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            var previous = _previousCpuTimes;
            var current = await ReadCpuTimesAsync(cancellationToken).ConfigureAwait(false);
            if (previous is null || current is null) return 0.0;

            var total = current.Value.Total - previous.Value.Total;
            if (total <= 0) return _cpuUsage;
            _previousCpuTimes = current;
            var idle = current.Value.Idle - previous.Value.Idle;
            return _cpuUsage = Math.Clamp((total - idle) * 100.0 / total, 0.0, 100.0);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine("Error getting CPU usage: " + ex.Message);
            return 0.0;
        }
    }

    private async Task<(long Total, long Idle)?> ReadCpuTimesAsync(CancellationToken cancellationToken)
    {
        var procStat = await File.ReadAllTextAsync(procStatPath, cancellationToken).ConfigureAwait(false);
        var parts = procStat.Split('\n').FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal))?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is null || parts.Length < 5) return null;

        // user, nice, system, idle, iowait, irq, softirq, steal; guest time is already counted in user.
        var times = parts.Skip(1).Take(8).Select(part => long.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        return (times.Sum(), times[3] + (times.Length > 4 ? times[4] : 0));
    }

    private async Task<double?> GetCpuTemperatureAsync(CancellationToken cancellationToken)
    {
        // Only sensors known to belong to the CPU: other zones can be the chipset, Wi-Fi or a fixed placeholder.
        return await ReadSensorAsync("hwmon", "name", "temp1_input",
                name => name is "coretemp" or "k10temp" or "zenpower", cancellationToken).ConfigureAwait(false)
            ?? await ReadSensorAsync("thermal", "type", "temp",
                type => type == "x86_pkg_temp" || type.Contains("cpu", StringComparison.OrdinalIgnoreCase),
                cancellationToken).ConfigureAwait(false);
    }

    private async Task<double?> ReadSensorAsync(string sensorClass, string nameFile, string valueFile,
        Func<string, bool> isCpu, CancellationToken cancellationToken)
    {
        var root = Path.Combine(sysClassPath, sensorClass);
        if (!Directory.Exists(root)) return null;
        foreach (var sensor in Directory.EnumerateDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
        {
            try
            {
                var namePath = Path.Combine(sensor, nameFile);
                var valuePath = Path.Combine(sensor, valueFile);
                if (!File.Exists(namePath) || !File.Exists(valuePath) ||
                    !isCpu((await File.ReadAllTextAsync(namePath, cancellationToken).ConfigureAwait(false)).Trim())) continue;
                var value = ParseNumber(await File.ReadAllTextAsync(valuePath, cancellationToken).ConfigureAwait(false));
                if (value.HasValue) return value / 1000.0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Unable to read CPU temperature: {ex.Message}");
            }
        }
        return null;
    }

    private async Task<IReadOnlyList<DrmGpu>> GetDrmGpusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(drmPath)) return [];
        var devices = new List<DrmGpu>();
        foreach (var card in Directory.EnumerateDirectories(drmPath, "card*").OrderBy(path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(card);
            if (!name.StartsWith("card", StringComparison.Ordinal) ||
                !int.TryParse(name.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
            try
            {
                var vendorFile = Path.Combine(card, "device", "vendor");
                if (!File.Exists(vendorFile)) continue;
                var vendorId = (await File.ReadAllTextAsync(vendorFile, cancellationToken).ConfigureAwait(false)).Trim().ToLowerInvariant();
                var vendor = vendorId switch { "0x1002" => "AMD", "0x10de" => "NVIDIA", "0x8086" => "Intel", _ => "Unknown" };
                var ueventPath = Path.Combine(card, "device", "uevent");
                var pci = File.Exists(ueventPath)
                    ? (await File.ReadAllLinesAsync(ueventPath, cancellationToken).ConfigureAwait(false))
                        .FirstOrDefault(line => line.StartsWith("PCI_SLOT_NAME=", StringComparison.Ordinal))?["PCI_SLOT_NAME=".Length..]
                    : null;
                if (pci is not null && !Regex.IsMatch(pci, @"\A[0-9a-fA-F]{4}:[0-9a-fA-F]{2}:[0-9a-fA-F]{2}\.[0-7]\z"))
                    pci = null;
                var id = pci is null ? $"drm:{name}" : $"pci:{pci.ToLowerInvariant()}";
                var description = pci is null ? $"{vendor} GPU ({name})" : $"{vendor} GPU ({name}, {pci})";
                devices.Add(new DrmGpu(new GpuDeviceInfo(id, description, vendor), card, pci));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Unable to inspect GPU {name}: {ex.Message}");
            }
        }
        return devices;
    }

    private async Task<(double? Usage, double? Temperature, string? Name)> GetGpuMetricsAsync(string? selectedGpuId, CancellationToken cancellationToken)
    {
        var devices = await GetDrmGpusAsync(cancellationToken).ConfigureAwait(false);
        var gpu = selectedGpuId is null
            ? devices.FirstOrDefault(device => device.Info.Vendor == "AMD") ?? devices.FirstOrDefault()
            : devices.FirstOrDefault(device => device.Info.Id == selectedGpuId);
        if (gpu is null) return (null, null, null);

        if (gpu.Info.Vendor == "NVIDIA" && gpu.PciAddress is not null)
        {
            var nvidia = await GetNvidiaMetricsAsync(gpu.PciAddress, cancellationToken).ConfigureAwait(false);
            if (nvidia.Usage.HasValue || nvidia.Temperature.HasValue)
                return (nvidia.Usage, nvidia.Temperature, nvidia.Name ?? gpu.Info.Name);
        }
        var (usage, temperature) = await GetDrmMetricsAsync(gpu.Path, cancellationToken).ConfigureAwait(false);
        return (usage, temperature, gpu.Info.Name);
    }

    private async Task<(double? Usage, double? Temperature, string? Name)> GetNvidiaMetricsAsync(string pci, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = nvidiaExecutable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add($"--id={pci}");
        process.StartInfo.ArgumentList.Add("--query-gpu=name,utilization.gpu,temperature.gpu");
        process.StartInfo.ArgumentList.Add("--format=csv,noheader,nounits");
        try
        {
            if (!process.Start()) return (null, null, null);
            var stdout = ReadBoundedAsync(process.StandardOutput);
            var stderr = ReadBoundedAsync(process.StandardError);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                var output = await stdout.ConfigureAwait(false);
                var error = await stderr.ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    Debug.WriteLine($"nvidia-smi failed: {error}");
                    return (null, null, null);
                }
                var parts = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Split(',', StringSplitOptions.TrimEntries);
                if (parts is null || parts.Length < 3) return (null, null, null);
                return (ParseNumber(parts[1]), ParseNumber(parts[2]), parts[0]);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Debug.WriteLine("nvidia-smi timed out.");
                return (null, null, null);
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
        catch (Win32Exception ex)
        {
            Debug.WriteLine($"Unable to start nvidia-smi: {ex.Message}");
            return (null, null, null);
        }
    }

    private static async Task<(double? Usage, double? Temperature)> GetDrmMetricsAsync(string card, CancellationToken cancellationToken)
    {
        try
        {
            var busyFile = Path.Combine(card, "device", "gpu_busy_percent");
            var usage = File.Exists(busyFile) ? ParseNumber(await File.ReadAllTextAsync(busyFile, cancellationToken).ConfigureAwait(false)) : null;
            var hwmonRoot = Path.Combine(card, "device", "hwmon");
            if (!Directory.Exists(hwmonRoot)) return (usage, null);
            foreach (var hwmon in Directory.EnumerateDirectories(hwmonRoot).OrderBy(path => path, StringComparer.Ordinal))
            {
                var tempFile = Path.Combine(hwmon, "temp1_input");
                if (!File.Exists(tempFile)) continue;
                var temperature = ParseNumber(await File.ReadAllTextAsync(tempFile, cancellationToken).ConfigureAwait(false));
                if (temperature.HasValue) return (usage, temperature / 1000.0);
            }
            return (usage, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Unable to read GPU metrics: {ex.Message}");
            return (null, null);
        }
    }

    private static double? ParseNumber(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static async Task<string> ReadBoundedAsync(StreamReader reader)
    {
        var output = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            if (output.Length < 8192) output.Append(buffer, 0, Math.Min(count, 8192 - output.Length));
        return output.ToString();
    }
}