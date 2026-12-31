using GreenMan.Core.Interfaces;
using GreenMan.Platform.Windows;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class WindowsSystemTelemetryGpuTests
{
    [Fact]
    public async Task ListGpusAsync_UsesNvidiaUuidAsTheDeviceId()
    {
        var telemetry = new WindowsSystemTelemetry((arguments, _) =>
        {
            Assert.Equal(
                new[] { "--query-gpu=uuid,name", "--format=csv,noheader" },
                arguments);
            return Task.FromResult<string?>(
                "GPU-uuid-1, NVIDIA GeForce RTX 4090\nGPU-uuid-2, NVIDIA RTX A6000\nGPU-uuid-1, Duplicate\n");
        });

        var devices = await telemetry.ListGpusAsync();

        Assert.Equal(
            new[]
            {
                new GpuDeviceInfo("GPU-uuid-1", "NVIDIA GeForce RTX 4090", "NVIDIA"),
                new GpuDeviceInfo("GPU-uuid-2", "NVIDIA RTX A6000", "NVIDIA")
            },
            devices);
    }

    [Fact]
    public async Task GetSnapshotAsync_QueriesExactlyTheSelectedUuid()
    {
        IReadOnlyList<string>? metricArguments = null;
        var telemetry = new WindowsSystemTelemetry((arguments, _) =>
        {
            if (arguments[0] == "--query-gpu=uuid,name")
            {
                return Task.FromResult<string?>("GPU-uuid-1, First GPU\nGPU-uuid-2, Selected GPU\n");
            }

            metricArguments = arguments;
            return Task.FromResult<string?>("73, 61\n");
        })
        {
            SelectedGpuId = "GPU-uuid-2"
        };

        var snapshot = await telemetry.GetSnapshotAsync();

        Assert.Equal(
            new[]
            {
                "--id",
                "GPU-uuid-2",
                "--query-gpu=utilization.gpu,temperature.gpu",
                "--format=csv,noheader,nounits"
            },
            metricArguments);
        Assert.Equal("Selected GPU", snapshot.ActiveGpuName);
        Assert.Equal(73, snapshot.GpuUsagePercent);
        Assert.Equal(61, snapshot.GpuTemperatureC);
    }

    [Fact]
    public async Task GetSnapshotAsync_DefaultsToFirstGpuWhenNoSelectionExists()
    {
        var queriedId = (string?)null;
        var telemetry = new WindowsSystemTelemetry((arguments, _) =>
        {
            if (arguments[0] == "--query-gpu=uuid,name")
            {
                return Task.FromResult<string?>("GPU-first, First GPU\nGPU-second, Second GPU\n");
            }

            queriedId = arguments[1];
            return Task.FromResult<string?>("10, 40\n");
        });

        await telemetry.GetSnapshotAsync();

        Assert.Equal("GPU-first", queriedId);
    }

    [Fact]
    public async Task GetSnapshotAsync_DoesNotSubstituteWhenSelectedGpuIsAbsent()
    {
        var queryCount = 0;
        var telemetry = new WindowsSystemTelemetry((arguments, _) =>
        {
            queryCount++;
            return Task.FromResult<string?>("GPU-available, Available GPU\n");
        })
        {
            SelectedGpuId = "GPU-disconnected"
        };

        var snapshot = await telemetry.GetSnapshotAsync();

        Assert.Equal(1, queryCount);
        Assert.Null(snapshot.ActiveGpuName);
        Assert.Null(snapshot.GpuUsagePercent);
        Assert.Null(snapshot.GpuTemperatureC);
    }

    [Fact]
    public async Task ListGpusAsync_ReturnsEmptyWhenNvidiaSmiIsUnavailable()
    {
        var telemetry = new WindowsSystemTelemetry((_, _) => Task.FromResult<string?>(null));

        var devices = await telemetry.ListGpusAsync();

        Assert.Empty(devices);
    }

    [Fact]
    public async Task ListGpusAsync_DoesNotSwallowUnexpectedErrors()
    {
        var telemetry = new WindowsSystemTelemetry((_, _) =>
            Task.FromException<string?>(new InvalidOperationException("Unexpected runner failure.")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => telemetry.ListGpusAsync());
    }

    [Fact]
    public async Task ListGpusAsync_RespectsCancellationBeforeStartingTheCommand()
    {
        var runnerCalled = false;
        var telemetry = new WindowsSystemTelemetry((_, _) =>
        {
            runnerCalled = true;
            return Task.FromResult<string?>(string.Empty);
        });
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => telemetry.ListGpusAsync(cancellationSource.Token));

        Assert.False(runnerCalled);
    }
}
