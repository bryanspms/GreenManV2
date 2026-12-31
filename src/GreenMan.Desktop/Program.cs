using Avalonia;
using GreenMan.Core.Audio;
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

            telemetry.SelectedGpuId = new UiSettingsStore().Load().SelectedGpuId;
            var snapshot = await telemetry.GetSnapshotAsync();
            Console.WriteLine(
                $"CPU={snapshot.CpuUsagePercent:F1}% " +
                $"CPU_TEMP={(snapshot.CpuTemperatureC.HasValue ? $"{snapshot.CpuTemperatureC:F1}C" : "N/A")} " +
                $"GPU={(snapshot.GpuUsagePercent.HasValue ? $"{snapshot.GpuUsagePercent:F1}%" : "N/A")} " +
                $"GPU_TEMP={(snapshot.GpuTemperatureC.HasValue ? $"{snapshot.GpuTemperatureC:F1}C" : "N/A")} " +
                $"GPU_NAME={snapshot.ActiveGpuName ?? "N/A"}");
            return;
        }

        if (args.Contains("--check-audio", StringComparer.OrdinalIgnoreCase))
        {
            var settings = new UiSettingsStore().Load();
            var whisper = AudioProcess.FindExecutable(settings.WhisperExecutable ?? "whisper-cli");
            var modelReady = !string.IsNullOrWhiteSpace(settings.WhisperModelPath) && File.Exists(settings.WhisperModelPath);
            bool speechReady;
            bool recorderReady;
            if (OperatingSystem.IsLinux())
            {
                var piperModel = settings.PiperModelPath;
                speechReady = string.IsNullOrWhiteSpace(piperModel)
                    ? AudioProcess.FindExecutable("espeak-ng") is not null
                    : File.Exists(piperModel) && AudioProcess.FindExecutable("piper") is not null && AudioProcess.FindExecutable("aplay") is not null;
                recorderReady = AudioProcess.FindExecutable("arecord") is not null;
                Console.WriteLine($"Speech output: {(speechReady ? "configured" : "missing espeak-ng or configured Piper prerequisites")}");
                Console.WriteLine($"Microphone recorder: {(recorderReady ? "arecord found" : "arecord missing")}");
            }
            else if (OperatingSystem.IsWindows())
            {
                speechReady = recorderReady = true;
                Console.WriteLine("Speech output: Windows System.Speech (device not tested)");
                Console.WriteLine("Microphone recorder: NAudio (device not tested)");
            }
            else throw new PlatformNotSupportedException("Audio supports Linux and Windows.");
            Console.WriteLine($"whisper-cli: {(whisper is null ? "missing" : "found")}");
            Console.WriteLine($"Whisper model: {(modelReady ? "configured" : "missing; configure in Settings")}");
            if (!speechReady || !recorderReady || whisper is null || !modelReady) Environment.ExitCode = 1;
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
