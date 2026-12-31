using GreenMan.Core.Interfaces;
using NAudio;
using NAudio.Wave;

namespace GreenMan.Platform.Windows;

public sealed class WindowsAudioRecorder : IAudioRecorder
{
    private const int MaxBytes = 16000 * 2 * 60;

    public async Task RecordAsync(string outputPath, CancellationToken stopToken)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows recording requires Windows.");
        try
        {
            await Task.Run(() => RecordWindowsAsync(outputPath, stopToken), CancellationToken.None).ConfigureAwait(false);
        }
        catch (MmException ex) { throw new IOException("Microphone recording failed.", ex); }
    }

    private static async Task RecordWindowsAsync(string outputPath, CancellationToken stopToken)
    {
        stopToken.ThrowIfCancellationRequested();
        using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var wave = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1) };
        using var writer = new WaveFileWriter(output, wave.WaveFormat);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopToken, limit.Token);
        var completed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = 0;
        wave.DataAvailable += (_, e) =>
        {
            var count = Math.Min(e.BytesRecorded, MaxBytes - written);
            if (count > 0) { writer.Write(e.Buffer, 0, count); written += count; }
            if (written >= MaxBytes) limit.Cancel();
        };
        wave.RecordingStopped += (_, e) => completed.TrySetResult(e.Exception);
        wave.StartRecording();
        await Task.Delay(100).ConfigureAwait(false);
        using var registration = stop.Token.Register(() =>
        {
            try { wave.StopRecording(); }
            catch (Exception ex) when (ex is MmException or InvalidOperationException) { completed.TrySetResult(ex); }
        });
        var error = await completed.Task.WaitAsync(TimeSpan.FromSeconds(70)).ConfigureAwait(false);
        if (error is not null) throw new IOException("Microphone recording failed.", error);
        if (written == 0) throw new IOException("The microphone returned no audio.");
    }
}
