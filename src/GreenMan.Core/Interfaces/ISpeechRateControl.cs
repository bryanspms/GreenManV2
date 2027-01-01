namespace GreenMan.Core.Interfaces;

/// <summary>Controls the nominal speech speed for the next utterance.</summary>
public interface ISpeechRateControl
{
    double Speed { get; set; }
}
