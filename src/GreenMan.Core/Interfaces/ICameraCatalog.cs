namespace GreenMan.Core.Interfaces;

public sealed record MediaDeviceInfo(string Id, string Name);

public interface ICameraCatalog
{
    Task<IReadOnlyList<MediaDeviceInfo>> ListCamerasAsync(CancellationToken cancellationToken = default);
}
