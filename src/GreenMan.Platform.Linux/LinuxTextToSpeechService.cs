using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;

namespace GreenMan.Platform.Linux;

/// <summary>
/// Lip sync is available for Piper output only. Frames are timed from the start of the playback process,
/// so audio device or sound server latency is not compensated. espeak-ng plays audio itself and is not synchronized.
/// </summary>
public sealed class LinuxTextToSpeechService(Func<string?> piperModel, string espeakExecutable = "espeak-ng",
    string piperExecutable = "piper", string playbackExecutable = "aplay") : ITextToSpeechService, ISpeechAnimationSource
{
    public event Action<AvatarLipSyncFrame>? LipSyncFrame;
    public event Action<bool>? LipSyncAvailable;

    public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 100_000) throw new InvalidDataException("Speech text exceeds the 100,000 character limit.");
        try { await SpeakCoreAsync(text, cancellationToken).ConfigureAwait(false); }
        finally { Publish(default); }
    }

    private void Publish(AvatarLipSyncFrame frame) => LipSync.Publish(LipSyncFrame, frame);

    private async Task SpeakCoreAsync(string text, CancellationToken cancellationToken)
    {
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
            await PlayAsync(aplay, temp.File("speech.wav"), cancellationToken).ConfigureAwait(false);
            return;
        }
        var espeak = AudioProcess.FindExecutable(espeakExecutable)
            ?? throw new InvalidOperationException("Install espeak-ng or configure a Piper voice model.");
        LipSync.Publish(LipSyncAvailable, false);
        await AudioProcess.RunAsync(espeak, ["--stdin"], text, TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
    }

    private async Task PlayAsync(string aplay, string wave, CancellationToken cancellationToken)
    {
        // A WAV that cannot be analyzed is still played, just without lip sync.
        IReadOnlyList<AvatarLipSyncFrame> frames = [];
        var canAnimate = LipSyncFrame is not null && AudioEnvelopeAnalyzer.TryAnalyze(wave, out frames);
        LipSync.Publish(LipSyncAvailable, canAnimate);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var animation = Task.CompletedTask;
        try
        {
            await AudioProcess.RunAsync(aplay, ["-q", wave], null, TimeSpan.FromMinutes(10), cancellationToken,
                () => animation = Task.Run(() => LipSync.PlayAsync(frames, AudioEnvelopeAnalyzer.FrameDuration, Publish, stop.Token)))
                .ConfigureAwait(false);
        }
        finally
        {
            // Waiting here guarantees that no speech frame can follow the final silent frame.
            await stop.CancelAsync().ConfigureAwait(false);
            await animation.ConfigureAwait(false);
        }
    }
}
