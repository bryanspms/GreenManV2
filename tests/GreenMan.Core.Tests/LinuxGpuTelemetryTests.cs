using GreenMan.Platform.Linux;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class LinuxGpuTelemetryTests
{
    [Fact]
    public async Task EnumeratesCardsPrefersAmdAndKeepsSelectionAcrossCardRenumbering()
    {
        var root = Path.Combine(Path.GetTempPath(), "greenman-gpus-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            AddCard(root, "card0", "0x8086", "0000:00:02.0", "5", "41000");
            AddCard(root, "card1", "0x1002", "0000:09:00.0", "67", "57000");
            Directory.CreateDirectory(Path.Combine(root, "card1-DP-1"));
            var telemetry = new LinuxSystemTelemetry(root, Path.Combine(root, "missing-nvidia-smi"));

            var devices = await telemetry.ListGpusAsync();
            Assert.Equal(2, devices.Count);
            Assert.Contains(devices, gpu => gpu.Id == "pci:0000:09:00.0" && gpu.Vendor == "AMD" && gpu.Name.Contains("card1"));
            var automatic = await telemetry.GetSnapshotAsync();
            Assert.Equal(67, automatic.GpuUsagePercent);
            Assert.Equal(57, automatic.GpuTemperatureC);

            telemetry.SelectedGpuId = "pci:0000:00:02.0";
            var intel = await telemetry.GetSnapshotAsync();
            Assert.Equal(5, intel.GpuUsagePercent);
            Assert.Equal(41, intel.GpuTemperatureC);
            Directory.Move(Path.Combine(root, "card0"), Path.Combine(root, "card4"));
            Assert.Equal(5, (await telemetry.GetSnapshotAsync()).GpuUsagePercent);

            telemetry.SelectedGpuId = "pci:0000:10:00.0";
            var missing = await telemetry.GetSnapshotAsync();
            Assert.Null(missing.GpuUsagePercent);
            Assert.Null(missing.GpuTemperatureC);
            Assert.Null(missing.ActiveGpuName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task QueriesOnlySelectedNvidiaPciDevice()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Path.Combine(Path.GetTempPath(), "greenman-nvidia-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            AddCard(root, "card0", "0x10de", "0000:01:00.0", "9", "40000");
            AddCard(root, "card1", "0x10de", "0000:03:00.0", "11", "42000");
            var executable = Path.Combine(root, "nvidia-smi");
            await File.WriteAllTextAsync(executable,
                "#!/bin/sh\n[ \"$1\" = '--id=0000:03:00.0' ] || exit 1\nprintf 'Test GPU, 73, 62\\n'\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var telemetry = new LinuxSystemTelemetry(root, executable) { SelectedGpuId = "pci:0000:03:00.0" };
            var result = await telemetry.GetSnapshotAsync();
            Assert.Equal("Test GPU", result.ActiveGpuName);
            Assert.Equal(73, result.GpuUsagePercent);
            Assert.Equal(62, result.GpuTemperatureC);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => telemetry.ListGpusAsync(cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => telemetry.GetSnapshotAsync(cancelled.Token));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void AddCard(string root, string name, string vendor, string pci, string usage, string temperature)
    {
        var device = Path.Combine(root, name, "device");
        var hwmon = Path.Combine(device, "hwmon", "hwmon0");
        Directory.CreateDirectory(hwmon);
        File.WriteAllText(Path.Combine(device, "vendor"), vendor);
        File.WriteAllText(Path.Combine(device, "uevent"), $"PCI_SLOT_NAME={pci}\n");
        File.WriteAllText(Path.Combine(device, "gpu_busy_percent"), usage);
        File.WriteAllText(Path.Combine(hwmon, "temp1_input"), temperature);
    }
}
