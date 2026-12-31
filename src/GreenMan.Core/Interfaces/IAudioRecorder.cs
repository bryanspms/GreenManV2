namespace GreenMan.Core.Interfaces;

public interface IAudioRecorder
{
    Task RecordAsync(string outputPath, CancellationToken stopToken);
}
