namespace GreenMan.Core.Interfaces;

public record GpuDeviceInfo(string Id, string Name, string Vendor);

public record SystemMetricsSnapshot(
    double CpuUsagePercent,
    double? CpuTemperatureC,
    double? GpuUsagePercent,
    double? GpuTemperatureC,
    string? ActiveGpuName,
    DateTimeOffset TimestampUtc);

public interface ISystemTelemetry
{
    string? SelectedGpuId { get; set; }
    Task<IReadOnlyList<GpuDeviceInfo>> ListGpusAsync(CancellationToken cancellationToken = default);
    Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
