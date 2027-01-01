namespace GreenMan.Core.Interfaces;

/// <summary>Optional word progress for the exact text passed to the speech service.</summary>
public interface ISpeechWordTimingSource
{
    /// <summary>Raised on background threads with UTF-16 offsets into the spoken text.</summary>
    event Action<SpeechWordProgress>? WordSpoken;
}

public readonly record struct SpeechWordProgress(int Start, int Length, bool IsApproximate);
