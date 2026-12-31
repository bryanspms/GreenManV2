using System.Security.AccessControl;
using System.Security.Principal;

namespace GreenMan.Core.Audio;

public sealed class TemporaryAudioDirectory : IDisposable
{
    public string Path { get; }

    public TemporaryAudioDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "greenman-audio-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsLinux())
            Directory.CreateDirectory(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new UnauthorizedAccessException("Could not identify the current Windows user.");
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(user);
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(Path).Create(security);
        }
        else throw new PlatformNotSupportedException("Audio supports Linux and Windows.");
    }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        foreach (var name in new[] { "recording.wav", "speech.wav", "transcript.txt" })
            System.IO.File.Delete(File(name));
        Directory.Delete(Path);
    }
}
