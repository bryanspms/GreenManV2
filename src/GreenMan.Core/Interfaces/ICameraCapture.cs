namespace GreenMan.Core.Interfaces;

public interface ICameraCapture
{
    /// <summary>Opens a camera; null picks the first one. A missing camera is never substituted.</summary>
    Task<ICameraSession> StartAsync(string? deviceId, CancellationToken cancellationToken = default);
}

/// <summary>An open camera. Disposing it stops the stream and releases the device.</summary>
public interface ICameraSession : IDisposable
{
    /// <summary>Raised off the UI thread with each JPEG frame.</summary>
    event Action<byte[]>? FrameAvailable;

    /// <summary>Completes when the session is disposed, and faults if the camera stops by itself.</summary>
    Task Ended { get; }

    /// <summary>The latest JPEG frame, once the camera has had time to adjust its exposure.</summary>
    Task<byte[]> SnapshotAsync(CancellationToken cancellationToken = default);
}
