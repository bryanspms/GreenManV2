using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Windows;

public sealed class WindowsSystemTelemetry : ISystemTelemetry
{
    public Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        // Stub for Chunk 1.1; will use PerformanceCounter / WMI / vendor APIs
        return Task.FromResult(new SystemMetricsSnapshot(
            CpuUsagePercent: 0,
            CpuTemperatureC: null,
            GpuUsagePercent: null,
            GpuTemperatureC: null,
            ActiveGpuName: null,
            TimestampUtc: DateTimeOffset.UtcNow));
    }
}
