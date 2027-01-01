using GreenMan.Core.Interfaces;

namespace GreenMan.Core.Audio;

public sealed class WhisperSpeechToTextService(string modelPath, string executable = "whisper-cli") : ISpeechToTextService
{
    public void EnsureAvailable()
    {
        if (AudioProcess.FindExecutable(executable) is null)
            throw new InvalidOperationException("whisper-cli was not found. Configure its path in Settings.");
        if (string.IsNullOrWhiteSpace(modelPath) || !System.IO.File.Exists(modelPath))
            throw new InvalidOperationException("Configure an existing whisper.cpp GGML model in Settings.");
    }

    public async Task<string> TranscribeAsync(string audioFilePath, CancellationToken cancellationToken = default)
    {
        EnsureAvailable();
        var binary = AudioProcess.FindExecutable(executable)
            ?? throw new InvalidOperationException("whisper-cli is no longer available.");
        if (!System.IO.File.Exists(audioFilePath)) throw new FileNotFoundException("Audio recording not found.", audioFilePath);
        using var temp = new TemporaryAudioDirectory();
        await AudioProcess.RunAsync(binary,
            ["-m", System.IO.Path.GetFullPath(modelPath), "-f", System.IO.Path.GetFullPath(audioFilePath),
             "-otxt", "-of", temp.File("transcript"), "-nt", "-np"],
            null, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
        var resultPath = temp.File("transcript.txt");
        var info = new FileInfo(resultPath);
        if (!info.Exists) throw new IOException("whisper-cli did not produce a transcript.");
        if (info.Length > 256 * 1024) throw new InvalidDataException("Transcript exceeds the 256 KiB limit.");
        var text = (await System.IO.File.ReadAllTextAsync(resultPath, cancellationToken).ConfigureAwait(false)).Trim();
        if (text.Length == 0) throw new NoSpeechException();
        return text;
    }
}

public sealed class NoSpeechException() : InvalidOperationException("No speech was recognized.");
