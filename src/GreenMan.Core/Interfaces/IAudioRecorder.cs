namespace GreenMan.Core.Interfaces;

public interface IAudioRecorder
{
    /// <summary>The microphone to record from, or null for the system default.</summary>
    string? SelectedDeviceId { get; set; }
    Task<IReadOnlyList<MediaDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default);
    /// <param name="onAudio">Receives the 16 kHz mono 16-bit samples as they arrive, off the UI thread.</param>
    Task RecordAsync(string outputPath, CancellationToken stopToken, Action<ReadOnlyMemory<byte>>? onAudio = null);
}
