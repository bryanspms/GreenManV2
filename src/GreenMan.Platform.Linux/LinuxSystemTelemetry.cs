using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Linux;

public sealed class LinuxSystemTelemetry : ISystemTelemetry
{
    public Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        // Stub for Chunk 1.1; will read /proc/stat, /sys/class/thermal, and /sys/class/drm (AMDGPU)
        return Task.FromResult(new SystemMetricsSnapshot(
            CpuUsagePercent: 0,
            CpuTemperatureC: null,
            GpuUsagePercent: null,
            GpuTemperatureC: null,
            ActiveGpuName: null,
            TimestampUtc: DateTimeOffset.UtcNow));
    }
}
