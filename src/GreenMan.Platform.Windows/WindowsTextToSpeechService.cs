using System.Speech.Synthesis;
using System.Runtime.Versioning;
using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;

namespace GreenMan.Platform.Windows;

/// <summary>Lip sync follows System.Speech viseme events; no audio samples are analyzed.</summary>
public sealed class WindowsTextToSpeechService : ITextToSpeechService, ISpeechAnimationSource, ISpeechWordTimingSource, ISpeechRateControl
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

    public Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 100_000) throw new InvalidDataException("Speech text exceeds the 100,000 character limit.");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows speech requires Windows.");
        var rate = SpeechSpeed.WindowsRate(Speed);
        return Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows speech requires Windows.");
            return SpeakWindowsAsync(text, rate, cancellationToken);
        }, cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private async Task SpeakWindowsAsync(string text, int rate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var speaker = new SpeechSynthesizer();
        speaker.Rate = rate;
        var completed = new TaskCompletionSource<SpeakCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        speaker.SpeakCompleted += (_, e) => completed.TrySetResult(e);
        var gate = new Lock();
        var stopped = false;
        var receivingVisemes = false;
        speaker.SpeakProgress += (_, e) =>
        {
            lock (gate)
                if (!stopped && !cancellationToken.IsCancellationRequested)
                    LipSync.Publish(WordSpoken, new SpeechWordProgress(e.CharacterPosition, e.CharacterCount, false));
        };
        speaker.VisemeReached += (_, e) =>
        {
            lock (gate)
                if (!stopped && !cancellationToken.IsCancellationRequested)
                {
                    if (!receivingVisemes)
                    {
                        receivingVisemes = true;
                        LipSync.Publish(LipSyncAvailable, true);
                    }
                    LipSync.Publish(LipSyncFrame, SapiVisemeMapper.Map(e.Viseme));
                }
        };
        try
        {
            LipSync.Publish(LipSyncAvailable, false);
            speaker.SetOutputToDefaultAudioDevice();
            speaker.SpeakAsync(text);
            using var registration = cancellationToken.Register(speaker.SpeakAsyncCancelAll);
            var result = await completed.Task.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Error is not null) throw new IOException("Speech playback failed.", result.Error);
            if (result.Cancelled) throw new OperationCanceledException("Speech playback was cancelled.");
        }
        finally
        {
            lock (gate)
            {
                stopped = true;
                LipSync.Publish(LipSyncFrame, default(AvatarLipSyncFrame));
            }
        }
    }
}
