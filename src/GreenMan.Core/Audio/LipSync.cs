using System.Diagnostics;
using GreenMan.Core.Models;

namespace GreenMan.Core.Audio;

public static class LipSync
{
    /// <summary>Invokes each subscriber, isolating speech playback from subscriber exceptions.</summary>
    public static void Publish<T>(Action<T>? subscribers, T value)
    {
        if (subscribers is null) return;
        foreach (var subscriber in subscribers.GetInvocationList().Cast<Action<T>>())
        {
            try { subscriber(value); }
            catch (Exception ex) { Trace.TraceWarning($"Lip-sync subscriber failed: {ex.GetType().Name}"); }
        }
    }

    /// <summary>
    /// Publishes frames against a monotonic clock starting now, skipping any that are late.
    /// Returns normally when the frames run out or the token is cancelled.
    /// </summary>
    public static async Task PlayAsync(IReadOnlyList<AvatarLipSyncFrame> frames, TimeSpan frameDuration,
        Action<AvatarLipSyncFrame> publish, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var previous = -1L;
        while (!cancellationToken.IsCancellationRequested)
        {
            var index = clock.Elapsed.Ticks / frameDuration.Ticks;
            if (index >= frames.Count) return;
            if (index != previous) publish(frames[(int)(previous = index)]);
            var wait = TimeSpan.FromTicks((index + 1) * frameDuration.Ticks) - clock.Elapsed;
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(wait.TotalMilliseconds))), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        }
    }
}
