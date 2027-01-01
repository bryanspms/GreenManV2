using GreenMan.Core.Interfaces;

namespace GreenMan.Core.Video;

public abstract class CameraSession : ICameraSession
{
    public const int MaxWidth = 1024;
    public const int JpegQuality = 82;
    private static readonly TimeSpan Warmup = TimeSpan.FromSeconds(1);
    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _firstFrameTime;
    private byte[]? _latest;
    private int _disposed;

    public event Action<byte[]>? FrameAvailable;
    public Task Ended => _ended.Task;

    protected void Publish(byte[] jpeg)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Volatile.Write(ref _latest, jpeg);
        if (!_firstFrame.Task.IsCompleted)
        {
            _firstFrameTime = Environment.TickCount64;
            _firstFrame.TrySetResult();
        }
        FrameAvailable?.Invoke(jpeg);
    }

    protected void Fail(string message)
    {
        if (Volatile.Read(ref _disposed) == 0) _ended.TrySetException(new IOException(message));
    }

    public async Task<byte[]> SnapshotAsync(CancellationToken cancellationToken = default)
    {
        var ready = await Task.WhenAny(_firstFrame.Task, _ended.Task)
            .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        if (ready == _firstFrame.Task)
        {
            var wait = Warmup - TimeSpan.FromMilliseconds(Environment.TickCount64 - _firstFrameTime);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
        if (_ended.Task.IsCompleted)
        {
            await _ended.Task.ConfigureAwait(false);
            throw new IOException("The camera was closed.");
        }
        return Volatile.Read(ref _latest)!;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Release();
        _ended.TrySetResult();
    }

    protected abstract void Release();
}
