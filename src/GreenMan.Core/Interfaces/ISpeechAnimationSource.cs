using GreenMan.Core.Models;

namespace GreenMan.Core.Interfaces;

/// <summary>Optional capability of a speech service that can drive a mouth while it speaks.</summary>
public interface ISpeechAnimationSource
{
    /// <summary>
    /// Raised on background threads; subscribers must marshal to their UI thread. An all-zero frame means
    /// silence, and one is raised when speech ends, fails, or is cancelled. Backends that cannot
    /// synchronize raise only that silent frame.
    /// </summary>
    event Action<AvatarLipSyncFrame>? LipSyncFrame;

    /// <summary>Reports whether the current playback can provide synchronized animation frames.</summary>
    event Action<bool>? LipSyncAvailable;
}
