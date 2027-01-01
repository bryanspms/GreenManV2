using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Linux;

public sealed class LinuxAudioRecorder(string executableName = "arecord", string pipeWireDumpName = "pw-dump") : IAudioRecorder
{
    private const int MaxBytes = 16000 * 2 * 60;
    private const string AlsaPrefix = "plughw:";

    public string? SelectedDeviceId { get; set; }

    // PipeWire sources are preferred because raw ALSA devices can be held by the sound server.
    public async Task<IReadOnlyList<MediaDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        var dump = AudioProcess.FindExecutable(pipeWireDumpName);
        if (dump is not null)
        {
            try
            {
                var sources = ParsePipeWireSources(await ProcessOutput.ReadAsync(dump, [], cancellationToken).ConfigureAwait(false));
                if (sources.Count > 0) return sources;
            }
            catch (Exception ex) when (ex is IOException or JsonException or TimeoutException) { }
        }
        var executable = AudioProcess.FindExecutable(executableName)
            ?? throw new InvalidOperationException("Install arecord (alsa-utils) to record microphone audio.");
        return ParseAlsaDevices(await ProcessOutput.ReadAsync(executable, ["-l"], cancellationToken).ConfigureAwait(false));
    }

    private static List<MediaDeviceInfo> ParsePipeWireSources(string json)
    {
        var devices = new List<MediaDeviceInfo>();
        using var document = JsonDocument.Parse(json);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
                !info.TryGetProperty("props", out var props) || props.ValueKind != JsonValueKind.Object) continue;
            var mediaClass = Property(props, "media.class");
            var name = Property(props, "node.name");
            if (name is null || mediaClass is null ||
                !(mediaClass.StartsWith("Audio/Source", StringComparison.Ordinal) || mediaClass == "Audio/Duplex")) continue;
            devices.Add(new MediaDeviceInfo(name, Property(props, "node.description") ?? name));
        }
        return devices;

        static string? Property(JsonElement props, string key) =>
            props.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static List<MediaDeviceInfo> ParseAlsaDevices(string listing) =>
        Regex.Matches(listing, @"^card \d+: (\S+) \[(.*?)\], device (\d+): .*?\[(.*?)\]", RegexOptions.Multiline)
            .Select(match => new MediaDeviceInfo(
                $"{AlsaPrefix}CARD={match.Groups[1].Value},DEV={match.Groups[3].Value}",
                $"{match.Groups[2].Value} ({match.Groups[4].Value})"))
            .ToList();

    public async Task RecordAsync(string outputPath, CancellationToken stopToken, Action<ReadOnlyMemory<byte>>? onAudio = null)
    {
        stopToken.ThrowIfCancellationRequested();
        var executable = AudioProcess.FindExecutable(executableName)
            ?? throw new InvalidOperationException("Install arecord (alsa-utils) to record microphone audio.");
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "-q", "-t", "raw", "-f", "S16_LE", "-c", "1", "-r", "16000", "-d", "60" })
            startInfo.ArgumentList.Add(argument);
        if (SelectedDeviceId is { } deviceId)
        {
            // PipeWire silently substitutes the default source for a missing one, so check first.
            var devices = await ListDevicesAsync(stopToken).ConfigureAwait(false);
            if (devices.All(device => device.Id != deviceId))
                throw new IOException("The selected microphone is unavailable. Reconnect it or choose another in Settings.");
            startInfo.ArgumentList.Add("-D");
            if (deviceId.StartsWith(AlsaPrefix, StringComparison.Ordinal))
                startInfo.ArgumentList.Add(deviceId);
            else
            {
                startInfo.ArgumentList.Add($"pipewire:NODE=\"{deviceId}\"");
                startInfo.Environment["PIPEWIRE_PROPS"] = "{ node.dont-fallback = true node.dont-reconnect = true }";
            }
        }
        await using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 8192, FileOptions.Asynchronous);
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        WriteHeader(writer, 0);
        using var process = new Process { StartInfo = startInfo };
        try { if (!process.Start()) throw new IOException("Could not start arecord."); }
        catch (Win32Exception ex) { throw new IOException($"Could not start arecord: {ex.Message}", ex); }
        var stderr = AudioProcess.ReadBoundedAsync(process.StandardError);
        var copy = CopyAudioAsync(process.StandardOutput.BaseStream, output, onAudio);
        var exited = process.WaitForExitAsync();
        var stop = Task.Delay(Timeout.InfiniteTimeSpan, stopToken);
        var timeout = Task.Delay(TimeSpan.FromSeconds(65));
        try
        {
            var first = await Task.WhenAny(exited, copy, stop, timeout).ConfigureAwait(false);
            if (first == timeout) throw new TimeoutException("Microphone recording timed out.");
            var stopped = false;
            if (first == stop && !process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); stopped = true; }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            if (first == copy) await copy.ConfigureAwait(false);
            await exited.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            var length = await copy.ConfigureAwait(false);
            var error = await stderr.ConfigureAwait(false);
            if (!stopped && process.ExitCode != 0)
                throw new IOException($"arecord failed (exit {process.ExitCode}): {error}");
            if (length == 0 || length % 2 != 0) throw new IOException("The microphone returned no complete audio samples.");
            output.Position = 0;
            WriteHeader(writer, length);
            await output.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            await stderr.ConfigureAwait(false);
        }
    }

    private static async Task<int> CopyAudioAsync(Stream input, Stream output, Action<ReadOnlyMemory<byte>>? onAudio)
    {
        var buffer = new byte[8192];
        var total = 0;
        int count;
        while ((count = await input.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (total + count > MaxBytes) throw new InvalidDataException("Recording exceeds the 60-second limit.");
            await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
            total += count;
            onAudio?.Invoke(buffer.AsMemory(0, count));
        }
        return total;
    }

    private static void WriteHeader(BinaryWriter writer, int bytes)
    {
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(16000);
        writer.Write(32000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
        writer.Flush();
    }
}
