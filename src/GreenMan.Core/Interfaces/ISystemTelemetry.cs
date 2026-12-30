namespace GreenMan.Core.Interfaces;

public record SystemMetricsSnapshot(
    double CpuUsagePercent,
    double? CpuTemperatureC,
    double? GpuUsagePercent,
    double? GpuTemperatureC,
    string? ActiveGpuName,
    DateTimeOffset TimestampUtc);

public interface ISystemTelemetry
{
    Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
