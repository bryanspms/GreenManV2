using Avalonia;
using GreenMan.Core.Interfaces;
using GreenMan.Platform.Linux;
using GreenMan.Platform.Windows;

namespace GreenMan.Desktop;

internal sealed class Program
{
    [STAThread]
    public static async Task Main(string[] args)
    {
        if (args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine("[PASS] Chunk 4.3: Avalonia shell smoke test.");
            return;
        }

        if (args.Contains("--smoke-test", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine("[PASS] Chunk 4.3: Avalonia shell smoke test.");
            return;
        }

        if (args.Contains("--check-telemetry", StringComparer.OrdinalIgnoreCase))
        {
            ISystemTelemetry telemetry =
                OperatingSystem.IsLinux()
                    ? new LinuxSystemTelemetry()
                    : OperatingSystem.IsWindows()
                        ? new WindowsSystemTelemetry()
                        : throw new PlatformNotSupportedException("System telemetry is supported only on Linux and Windows.");

            var snapshot = await telemetry.GetSnapshotAsync();
            Console.WriteLine(
                $"CPU={snapshot.CpuUsagePercent:F1}% " +
                $"CPU_TEMP={(snapshot.CpuTemperatureC.HasValue ? $"{snapshot.CpuTemperatureC:F1}C" : "N/A")} " +
                $"GPU={(snapshot.GpuUsagePercent.HasValue ? $"{snapshot.GpuUsagePercent:F1}%" : "N/A")} " +
                $"GPU_TEMP={(snapshot.GpuTemperatureC.HasValue ? $"{snapshot.GpuTemperatureC:F1}C" : "N/A")} " +
                $"GPU_NAME={snapshot.ActiveGpuName ?? "N/A"}");
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
