using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using System.Globalization;
using System.Text.Json;

namespace GreenMan.Platform.Linux;

/// <summary>
/// Lip sync is available for Piper output only. Frames are timed from the start of the playback process,
/// so audio device or sound server latency is not compensated. espeak-ng plays audio itself and is not synchronized.
/// </summary>
public sealed class LinuxTextToSpeechService(Func<string?> piperModel, string espeakExecutable = "espeak-ng",
    string piperExecutable = "piper", string playbackExecutable = "aplay") : ITextToSpeechService, ISpeechAnimationSource, ISpeechWordTimingSource, ISpeechRateControl
{
    private double _speed = SpeechSpeed.Normal;
    public event Action<AvatarLipSyncFrame>? LipSyncFrame;
    public event Action<bool>? LipSyncAvailable;
    public event Action<SpeechWordProgress>? WordSpoken;
    public double Speed
    {
        get => Volatile.Read(ref _speed);
        set => Volatile.Write(ref _speed, SpeechSpeed.Validate(value));
    }

    public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 100_000) throw new InvalidDataException("Speech text exceeds the 100,000 character limit.");
        var speed = Speed;
        try { await SpeakCoreAsync(text, speed, cancellationToken).ConfigureAwait(false); }
        finally { Publish(default); }
    }

    private void Publish(AvatarLipSyncFrame frame) => LipSync.Publish(LipSyncFrame, frame);

    private async Task SpeakCoreAsync(string text, double speed, CancellationToken cancellationToken)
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
            var arguments = new List<string> { "--model", System.IO.Path.GetFullPath(model), "--output_file", temp.File("speech.wav") };
            if (speed != SpeechSpeed.Normal)
            {
                var lengthScale = ReadPiperLengthScale(model) / speed;
                arguments.Add("--length_scale");
                arguments.Add(lengthScale.ToString("G17", CultureInfo.InvariantCulture));
            }
            await AudioProcess.RunAsync(piper, arguments,
                text, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
            if (!System.IO.File.Exists(temp.File("speech.wav"))) throw new IOException("Piper did not produce audio.");
            if (new FileInfo(temp.File("speech.wav")).Length > 64 * 1024 * 1024)
                throw new InvalidDataException("Piper audio exceeds the 64 MiB limit.");
            await PlayAsync(aplay, temp.File("speech.wav"), text, speed, cancellationToken).ConfigureAwait(false);
            return;
        }
        var espeak = AudioProcess.FindExecutable(espeakExecutable)
            ?? throw new InvalidOperationException("Install espeak-ng or configure a Piper voice model.");
        LipSync.Publish(LipSyncAvailable, false);
        var wordsPerMinute = SpeechSpeed.EspeakWordsPerMinute(speed);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timing = Task.CompletedTask;
        try
        {
            await AudioProcess.RunAsync(espeak, ["--stdin", "-s", wordsPerMinute.ToString(CultureInfo.InvariantCulture)], text, TimeSpan.FromMinutes(10), cancellationToken,
                () => timing = StartTiming(text, null, wordsPerMinute, stop.Token)).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await timing.ConfigureAwait(false);
        }
    }

    private static double ReadPiperLengthScale(string model)
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.GetFullPath(model) + ".json"));
        if (!config.RootElement.TryGetProperty("inference", out var inference) ||
            !inference.TryGetProperty("length_scale", out var value)) return 1.0;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var scale) || !double.IsFinite(scale) || scale <= 0)
            throw new InvalidDataException("The Piper voice has an invalid inference length_scale.");
        return scale;
    }

    private Task StartTiming(string text, TimeSpan? duration, int wordsPerMinute, CancellationToken cancellationToken) =>
        WordSpoken is null ? Task.CompletedTask : Task.Run(() =>
            EstimatedSpeechTiming.PlayAsync(text, duration, word => LipSync.Publish(WordSpoken, word), cancellationToken, wordsPerMinute));

    private async Task PlayAsync(string aplay, string wave, string text, double speed, CancellationToken cancellationToken)
    {
        // A WAV that cannot be analyzed is still played, just without lip sync.
        IReadOnlyList<AvatarLipSyncFrame> frames = [];
        var canAnalyze = (LipSyncFrame is not null || WordSpoken is not null) && AudioEnvelopeAnalyzer.TryAnalyze(wave, out frames);
        var canAnimate = LipSyncFrame is not null && canAnalyze;
        LipSync.Publish(LipSyncAvailable, canAnimate);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var animation = Task.CompletedTask;
        var timing = Task.CompletedTask;
        try
        {
            await AudioProcess.RunAsync(aplay, ["-q", wave], null, TimeSpan.FromMinutes(10), cancellationToken,
                () =>
                {
                    if (canAnimate)
                        animation = Task.Run(() => LipSync.PlayAsync(frames, AudioEnvelopeAnalyzer.FrameDuration, Publish, stop.Token));
                    var duration = canAnalyze ? AudioEnvelopeAnalyzer.FrameDuration * frames.Count : (TimeSpan?)null;
                    timing = StartTiming(text, duration, SpeechSpeed.EspeakWordsPerMinute(speed), stop.Token);
                })
                .ConfigureAwait(false);
        }
        finally
        {
            // Waiting here guarantees that no speech frame can follow the final silent frame.
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(animation, timing).ConfigureAwait(false);
        }
    }
}
