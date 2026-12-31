using System.Speech.Synthesis;
using System.Runtime.Versioning;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Windows;

public sealed class WindowsTextToSpeechService : ITextToSpeechService
{
    public Task SpeakAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Length > 100_000) throw new InvalidDataException("Speech text exceeds the 100,000 character limit.");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows speech requires Windows.");
        return Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows speech requires Windows.");
            return SpeakWindowsAsync(text, cancellationToken);
        }, cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private static async Task SpeakWindowsAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var speaker = new SpeechSynthesizer();
        var completed = new TaskCompletionSource<SpeakCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        speaker.SpeakCompleted += (_, e) => completed.TrySetResult(e);
        speaker.SetOutputToDefaultAudioDevice();
        speaker.SpeakAsync(text);
        using var registration = cancellationToken.Register(speaker.SpeakAsyncCancelAll);
        var result = await completed.Task.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Error is not null) throw new IOException("Speech playback failed.", result.Error);
        if (result.Cancelled) throw new OperationCanceledException("Speech playback was cancelled.");
    }
}
