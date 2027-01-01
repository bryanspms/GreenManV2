using System.Buffers.Binary;

namespace GreenMan.Core.Audio;

/// <summary>Finds the end of a spoken sentence in 16 kHz mono 16-bit audio, by loudness.</summary>
public sealed class SpeechPauseDetector
{
    private const int WindowBytes = 640; // 20 ms
    private const int SpeechWindows = 15; // 300 ms of speech before a pause counts
    private const int PauseWindows = 65; // 1.3 s of quiet ends the sentence
    private const double MinimumLevel = 400;
    private readonly byte[] _window = new byte[WindowBytes];
    private int _filled;
    private int _loud;
    private int _quiet;
    private double _noise = double.MaxValue;

    public bool HeardSpeech => _loud >= SpeechWindows;

    /// <summary>Returns true once speech has been followed by a pause.</summary>
    public bool Add(ReadOnlySpan<byte> audio)
    {
        var ended = false;
        while (!audio.IsEmpty)
        {
            var count = Math.Min(audio.Length, WindowBytes - _filled);
            audio[..count].CopyTo(_window.AsSpan(_filled));
            _filled += count;
            audio = audio[count..];
            if (_filled < WindowBytes) break;
            _filled = 0;
            ended |= AddWindow();
        }
        return ended;
    }

    private bool AddWindow()
    {
        double sum = 0;
        for (var i = 0; i < WindowBytes; i += 2)
        {
            double sample = BinaryPrimitives.ReadInt16LittleEndian(_window.AsSpan(i));
            sum += sample * sample;
        }
        var level = Math.Sqrt(sum / (WindowBytes / 2));
        // The noise floor drops immediately and rises slowly, so speech does not become "noise".
        _noise = level < _noise ? level : _noise * 1.005 + 0.5;
        // Capped so that someone already talking when recording starts is not treated as background noise.
        if (level > Math.Max(MinimumLevel, Math.Min(_noise, 1000) * 3))
        {
            _loud++;
            _quiet = 0;
            return false;
        }
        _quiet++;
        if (_quiet != PauseWindows) return false;
        if (HeardSpeech) return true;
        _loud = 0; // A click or bump, not a sentence.
        return false;
    }
}
