using System.Buffers.Binary;
using GreenMan.Core.Models;

namespace GreenMan.Core.Audio;

/// <summary>Turns a WAV file into a loudness envelope. MouthFunnel is always zero: RMS cannot indicate lip rounding.</summary>
public static class AudioEnvelopeAnalyzer
{
    private const int FramesPerSecond = 40;
    private const long MaximumFileLength = 64 * 1024 * 1024;
    private const double NoiseFloor = 0.01;
    private const double FullScaleRms = 0.25;
    private const ushort Pcm = 1, IeeeFloat = 3, Extensible = 0xFFFE;

    public static TimeSpan FrameDuration { get; } = TimeSpan.FromSeconds(1.0 / FramesPerSecond);

    /// <summary>
    /// Supports RIFF/WAVE with 8/16/24/32-bit PCM or 32/64-bit float samples. Returns false, with no frames,
    /// for unsupported, malformed, truncated, oversized, or unreadable input.
    /// </summary>
    public static bool TryAnalyze(string path, out IReadOnlyList<AvatarLipSyncFrame> frames)
    {
        frames = [];
        try
        {
            using var stream = System.IO.File.OpenRead(path);
            if (stream.Length > MaximumFileLength || Analyze(stream) is not { } result) return false;
            frames = result;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static List<AvatarLipSyncFrame>? Analyze(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8)) return null;

        ushort format = 0, channels = 0, blockAlign = 0, bits = 0;
        var sampleRate = 0;
        Span<byte> description = stackalloc byte[40];
        while (stream.Length - stream.Position >= 8)
        {
            stream.ReadExactly(header[..8]);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            if (size > stream.Length - stream.Position) return null;
            var next = stream.Position + size + (size & 1);
            if (header[..4].SequenceEqual("fmt "u8))
            {
                if (size < 16) return null;
                description.Clear();
                stream.ReadExactly(description[..(int)Math.Min(size, description.Length)]);
                format = BinaryPrimitives.ReadUInt16LittleEndian(description);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(description[2..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(description[4..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(description[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(description[14..]);
                if (format == Extensible)
                {
                    ReadOnlySpan<byte> guidTail = [0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71];
                    if (size < 40 || !description[26..].SequenceEqual(guidTail)) return null;
                    format = BinaryPrimitives.ReadUInt16LittleEndian(description[24..]);
                }
            }
            else if (header[..4].SequenceEqual("data"u8))
            {
                var supported = format == Pcm && bits is 8 or 16 or 24 or 32 || format == IeeeFloat && bits is 32 or 64;
                if (!supported || channels is < 1 or > 8 || sampleRate is < 8000 or > 192_000 ||
                    blockAlign != channels * bits / 8 || size == 0 || size % blockAlign != 0) return null;
                return ReadEnvelope(stream, size / blockAlign, sampleRate, blockAlign, bits / 8, format == IeeeFloat);
            }
            stream.Position = Math.Min(next, stream.Length);
        }
        return null;
    }

    private static List<AvatarLipSyncFrame>? ReadEnvelope(Stream stream, long sampleCount, int sampleRate,
        int blockAlign, int width, bool isFloat)
    {
        var frames = new List<AvatarLipSyncFrame>();
        var buffer = new byte[(sampleRate / FramesPerSecond + 1) * blockAlign];
        long start = 0;
        for (long index = 1; start < sampleCount; index++)
        {
            // Boundaries come from the frame index so rates such as 22050 Hz do not drift.
            var end = Math.Min(sampleCount, index * sampleRate / FramesPerSecond);
            var window = buffer.AsSpan(0, (int)(end - start) * blockAlign);
            stream.ReadExactly(window);
            var sum = 0.0;
            for (var offset = 0; offset < window.Length; offset += width)
            {
                var sample = ReadSample(window.Slice(offset, width), isFloat);
                if (!double.IsFinite(sample)) return null;
                sample = Math.Clamp(sample, -1, 1);
                sum += sample * sample;
            }
            var rms = Math.Sqrt(sum / (window.Length / width));
            var energy = (float)Math.Clamp((rms - NoiseFloor) / (FullScaleRms - NoiseFloor), 0, 1);
            frames.Add(new AvatarLipSyncFrame(MathF.Sqrt(energy), 0, energy));
            start = end;
        }
        return frames;
    }

    private static double ReadSample(ReadOnlySpan<byte> bytes, bool isFloat) => bytes.Length switch
    {
        1 => (bytes[0] - 128) / 128.0,
        2 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768.0,
        3 => ((bytes[0] << 8 | bytes[1] << 16 | bytes[2] << 24) >> 8) / 8388608.0,
        4 => isFloat ? BinaryPrimitives.ReadSingleLittleEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648.0,
        _ => BinaryPrimitives.ReadDoubleLittleEndian(bytes)
    };
}
