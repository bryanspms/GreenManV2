using GreenMan.Platform.Linux;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class LinuxCpuTelemetryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("greenman-cpu-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string path, string content)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private LinuxSystemTelemetry Create(string procStat) =>
        new(Path.Combine(_root, "drm"), "missing-nvidia-smi", procStat, _root);

    [Fact]
    public async Task UsageCoversOnlyTheTimeSinceThePreviousSample()
    {
        var procStat = Write("stat", "cpu  900 0 0 100 0 0 0 0 0 0\n");
        var telemetry = Create(procStat);
        await telemetry.GetSnapshotAsync();

        // 100 more ticks: 25 busy, 60 idle, 15 waiting for I/O.
        Write("stat", "cpu  920 0 5 160 15 0 0 0 0 0\n");
        Assert.Equal(25, (await telemetry.GetSnapshotAsync()).CpuUsagePercent);

        // No ticks since the last sample keeps the last reading.
        Assert.Equal(25, (await telemetry.GetSnapshotAsync()).CpuUsagePercent);
    }

    [Fact]
    public async Task TemperatureComesFromACpuSensorOnly()
    {
        var procStat = Write("stat", "cpu  1 0 0 1\n");
        Write("thermal/thermal_zone0/type", "INT3400 Thermal\n");
        Write("thermal/thermal_zone0/temp", "20000\n");
        Write("hwmon/hwmon0/name", "nvme\n");
        Write("hwmon/hwmon0/temp1_input", "55000\n");
        var telemetry = Create(procStat);
        Assert.Null((await telemetry.GetSnapshotAsync()).CpuTemperatureC);

        Write("thermal/thermal_zone1/type", "x86_pkg_temp\n");
        Write("thermal/thermal_zone1/temp", "67000\n");
        Assert.Equal(67, (await telemetry.GetSnapshotAsync()).CpuTemperatureC);

        Write("hwmon/hwmon1/name", "coretemp\n");
        Write("hwmon/hwmon1/temp1_input", "63000\n");
        Assert.Equal(63, (await telemetry.GetSnapshotAsync()).CpuTemperatureC);
    }
}
