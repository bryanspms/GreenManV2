using GreenMan.Core.Interfaces;
using NAudio;
using NAudio.Wave;

namespace GreenMan.Platform.Windows;

public sealed class WindowsAudioRecorder : IAudioRecorder
{
    private const int MaxBytes = 16000 * 2 * 60;

    public string? SelectedDeviceId { get; set; }

    public Task<IReadOnlyList<MediaDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows recording requires Windows.");
        try
        {
            return Task.FromResult<IReadOnlyList<MediaDeviceInfo>>(ListWaveInDevices());
        }
        catch (MmException ex) { throw new IOException("Could not list microphones.", ex); }
    }

    // Device numbers shift when hardware changes, so the product name is the saved ID.
    private static List<MediaDeviceInfo> ListWaveInDevices()
    {
        var devices = new List<MediaDeviceInfo>();
        for (var number = 0; number < WaveInEvent.DeviceCount; number++)
        {
            var name = WaveInEvent.GetCapabilities(number).ProductName;
            var copy = devices.Count(device => device.Name == name || device.Name.StartsWith(name + " #", StringComparison.Ordinal));
            if (copy > 0) name = $"{name} #{copy + 1}";
            devices.Add(new MediaDeviceInfo(name, name));
        }
        return devices;
    }

    public async Task RecordAsync(string outputPath, CancellationToken stopToken, Action<ReadOnlyMemory<byte>>? onAudio = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows recording requires Windows.");
        var deviceId = SelectedDeviceId;
        try
        {
            await Task.Run(() => RecordWindowsAsync(outputPath, deviceId, stopToken, onAudio), CancellationToken.None).ConfigureAwait(false);
        }
        catch (MmException ex) { throw new IOException("Microphone recording failed.", ex); }
    }

    private static async Task RecordWindowsAsync(string outputPath, string? deviceId, CancellationToken stopToken,
        Action<ReadOnlyMemory<byte>>? onAudio)
    {
        stopToken.ThrowIfCancellationRequested();
        var deviceNumber = 0;
        if (deviceId is not null)
        {
            deviceNumber = ListWaveInDevices().FindIndex(device => device.Id == deviceId);
            if (deviceNumber < 0)
                throw new IOException("The selected microphone is unavailable. Reconnect it or choose another in Settings.");
        }
        using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var wave = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), DeviceNumber = deviceNumber };
        using var writer = new WaveFileWriter(output, wave.WaveFormat);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stopToken, limit.Token);
        var completed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = 0;
        wave.DataAvailable += (_, e) =>
        {
            var count = Math.Min(e.BytesRecorded, MaxBytes - written);
            if (count > 0) { writer.Write(e.Buffer, 0, count); written += count; onAudio?.Invoke(e.Buffer.AsMemory(0, count)); }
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
