using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Windows;

public sealed class WindowsCameraCatalog : ICameraCatalog
{
    // Older UVC webcams register in the Image class, which also holds scanners.
    private const string Query = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
        "Get-CimInstance Win32_PnPEntity -Filter \"PNPClass='Camera' OR (PNPClass='Image' AND Service='usbvideo')\" | " +
        "ForEach-Object { $_.PNPDeviceID + \"`t\" + $_.Name }";

    public async Task<IReadOnlyList<MediaDeviceInfo>> ListCamerasAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows cameras require Windows.");
        var output = await ProcessOutput.ReadAsync("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", Query], cancellationToken).ConfigureAwait(false);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('\t', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => new MediaDeviceInfo(parts[0], parts[1]))
            .ToList();
    }
}
