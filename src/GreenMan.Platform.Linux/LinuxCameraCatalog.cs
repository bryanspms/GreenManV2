using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Linux;

public sealed class LinuxCameraCatalog(string sysClassPath = "/sys/class/video4linux", string devPath = "/dev") : ICameraCatalog
{
    public Task<IReadOnlyList<MediaDeviceInfo>> ListCamerasAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<MediaDeviceInfo>>(() =>
        {
            var cameras = new List<MediaDeviceInfo>();
            if (!Directory.Exists(sysClassPath)) return cameras;
            foreach (var entry in Directory.GetDirectories(sysClassPath).Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Index 0 is a camera's capture node; higher indexes carry metadata.
                var index = Path.Combine(entry, "index");
                if (File.Exists(index) && File.ReadAllText(index).Trim() != "0") continue;
                var node = Path.GetFileName(entry);
                var nameFile = Path.Combine(entry, "name");
                var name = File.Exists(nameFile) ? File.ReadAllText(nameFile).Trim() : node;
                // USB cameras often report "Product: Product", cut off by the kernel's length limit.
                var parts = name.Split(": ", 2);
                if (parts.Length == 2 && parts[0].StartsWith(parts[1], StringComparison.Ordinal)) name = parts[0];
                cameras.Add(new MediaDeviceInfo(StablePath(node), name));
            }
            return cameras;
        }, cancellationToken);

    // /dev/videoN numbers can change between restarts; prefer the udev links.
    private string StablePath(string node)
    {
        foreach (var folder in new[] { "by-id", "by-path" })
        {
            var directory = Path.Combine(devPath, "v4l", folder);
            if (!Directory.Exists(directory)) continue;
            var link = Directory.GetFiles(directory).Order(StringComparer.Ordinal)
                .FirstOrDefault(path => Path.GetFileName(new FileInfo(path).LinkTarget) == node);
            if (link is not null) return link;
        }
        return Path.Combine(devPath, node);
    }
}
