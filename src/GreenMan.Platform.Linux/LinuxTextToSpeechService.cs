using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Linux;

public sealed class LinuxTextToSpeechService(Func<string?> piperModel, string espeakExecutable = "espeak-ng",
    string piperExecutable = "piper", string playbackExecutable = "aplay") : ITextToSpeechService
{
    public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 100_000) throw new InvalidDataException("Speech text exceeds the 100,000 character limit.");
        var model = piperModel();
        if (!string.IsNullOrWhiteSpace(model))
        {
            if (!System.IO.File.Exists(model)) throw new InvalidOperationException("The configured Piper voice model was not found.");
            var piper = AudioProcess.FindExecutable(piperExecutable)
                ?? throw new InvalidOperationException("Piper was not found on PATH. Install it or clear the Piper model setting to use espeak-ng.");
            var aplay = AudioProcess.FindExecutable(playbackExecutable)
                ?? throw new InvalidOperationException("aplay is required to play Piper speech.");
            using var temp = new TemporaryAudioDirectory();
            await AudioProcess.RunAsync(piper, ["--model", System.IO.Path.GetFullPath(model), "--output_file", temp.File("speech.wav")],
                text, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
            if (!System.IO.File.Exists(temp.File("speech.wav"))) throw new IOException("Piper did not produce audio.");
            if (new FileInfo(temp.File("speech.wav")).Length > 64 * 1024 * 1024)
                throw new InvalidDataException("Piper audio exceeds the 64 MiB limit.");
            await AudioProcess.RunAsync(aplay, ["-q", temp.File("speech.wav")], null, TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
            return;
        }
        var espeak = AudioProcess.FindExecutable(espeakExecutable)
            ?? throw new InvalidOperationException("Install espeak-ng or configure a Piper voice model.");
        await AudioProcess.RunAsync(espeak, ["--stdin"], text, TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
    }
}
