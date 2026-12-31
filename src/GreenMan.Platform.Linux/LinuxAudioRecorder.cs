using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Linux;

public sealed class LinuxAudioRecorder(string executableName = "arecord") : IAudioRecorder
{
    private const int MaxBytes = 16000 * 2 * 60;

    public async Task RecordAsync(string outputPath, CancellationToken stopToken)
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
        await using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 8192, FileOptions.Asynchronous);
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        WriteHeader(writer, 0);
        using var process = new Process { StartInfo = startInfo };
        try { if (!process.Start()) throw new IOException("Could not start arecord."); }
        catch (Win32Exception ex) { throw new IOException($"Could not start arecord: {ex.Message}", ex); }
        var stderr = AudioProcess.ReadBoundedAsync(process.StandardError);
        var copy = CopyAudioAsync(process.StandardOutput.BaseStream, output);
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

    private static async Task<int> CopyAudioAsync(Stream input, Stream output)
    {
        var buffer = new byte[8192];
        var total = 0;
        int count;
        while ((count = await input.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (total + count > MaxBytes) throw new InvalidDataException("Recording exceeds the 60-second limit.");
            await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
            total += count;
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
