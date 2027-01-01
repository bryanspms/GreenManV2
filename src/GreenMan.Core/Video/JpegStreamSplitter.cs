namespace GreenMan.Core.Video;

/// <summary>Cuts a stream of back-to-back JPEG images into separate frames.</summary>
public sealed class JpegStreamSplitter(int maxFrameBytes = 8 * 1024 * 1024)
{
    private readonly MemoryStream _frame = new();
    private bool _inFrame;
    private byte _previous;

    public void Add(ReadOnlySpan<byte> data, Action<byte[]> onFrame)
    {
        foreach (var value in data)
        {
            if (!_inFrame)
            {
                if (_previous == 0xFF && value == 0xD8)
                {
                    _inFrame = true;
                    _frame.SetLength(0);
                    _frame.WriteByte(0xFF);
                    _frame.WriteByte(0xD8);
                }
            }
            else
            {
                _frame.WriteByte(value);
                if (_previous == 0xFF && value == 0xD9)
                {
                    _inFrame = false;
                    onFrame(_frame.ToArray());
                }
                else if (_frame.Length > maxFrameBytes)
                    throw new InvalidDataException("A camera frame exceeds the size limit.");
            }
            _previous = value;
        }
    }
}
