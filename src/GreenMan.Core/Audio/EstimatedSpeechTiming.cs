using System.Diagnostics;
using System.Text.RegularExpressions;
using GreenMan.Core.Interfaces;

namespace GreenMan.Core.Audio;

/// <summary>Estimates word boundaries when a speech engine does not expose them.</summary>
public static partial class EstimatedSpeechTiming
{
    public static async Task PlayAsync(string text, TimeSpan? audioDuration,
        Action<SpeechWordProgress> publish, CancellationToken cancellationToken, int estimatedWordsPerMinute = 175)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(estimatedWordsPerMinute);
        var words = Words().Matches(text);
        if (words.Count == 0) return;

        var weights = new double[words.Count];
        var totalWeight = 0.0;
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i].Value;
            var pause = word[^1] is '.' or '!' or '?' ? 3.0 : word[^1] is ',' or ';' or ':' ? 1.5 : 0;
            totalWeight += weights[i] = Math.Clamp(word.Length, 2, 12) + pause;
        }

        var duration = audioDuration is { Ticks: > 0 } known
            ? known : TimeSpan.FromSeconds(words.Count * 60.0 / estimatedWordsPerMinute);
        var clock = Stopwatch.StartNew();
        var elapsedWeight = 0.0;
        for (var i = 0; i < words.Count && !cancellationToken.IsCancellationRequested; i++)
        {
            var due = TimeSpan.FromTicks((long)(duration.Ticks * (elapsedWeight / totalWeight)));
            var delay = due - clock.Elapsed;
            if (delay > TimeSpan.Zero)
            {
                try { await Task.Delay(delay, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            }
            if (cancellationToken.IsCancellationRequested) return;
            while (i + 1 < words.Count &&
                   clock.Elapsed.Ticks >= duration.Ticks * ((elapsedWeight + weights[i]) / totalWeight))
                elapsedWeight += weights[i++];
            var word = words[i];
            publish(new SpeechWordProgress(word.Index, word.Length, true));
            elapsedWeight += weights[i];
        }
    }

    [GeneratedRegex(@"\S+")]
    private static partial Regex Words();
}
