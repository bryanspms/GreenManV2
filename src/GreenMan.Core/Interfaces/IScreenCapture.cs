namespace GreenMan.Core.Interfaces;

public interface IScreenCapture
{
    Task<ChatImage> CaptureAsync(CancellationToken cancellationToken = default);
}
