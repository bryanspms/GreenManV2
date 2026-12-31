namespace GreenMan.Core.Interfaces;

public interface ISpeechToTextService
{
    Task<string> TranscribeAsync(string audioFilePath, CancellationToken cancellationToken = default);
}
