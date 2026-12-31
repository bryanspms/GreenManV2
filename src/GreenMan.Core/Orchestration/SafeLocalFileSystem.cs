using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using GreenMan.Core.Interfaces;
using Microsoft.Win32.SafeHandles;

namespace GreenMan.Core.Orchestration;

/// <summary>File operations that reject symbolic links and reparse points in every path component.</summary>
public sealed class SafeLocalFileSystem : IFileSystemTool
{
    public const int MaxFileBytes = 262144;
    public const int MaxDeleteBytes = 20 * 1024 * 1024;
    public sealed record FileFingerprint(long Length, byte[] Digest);
    public sealed record DirectoryEntry(string Name, bool IsDirectory, bool IsLink);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public async Task<string> ReadFileAsync(string path, CancellationToken cancellationToken = default)
    {
        using var parent = OpenParent(path);
        await using var stream = OpenRead(parent, Path.GetFileName(path));
        return await ReadStreamAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ReadStreamAsync(FileStream stream, CancellationToken cancellationToken)
    {
        if (stream.Length > MaxFileBytes) throw new InvalidDataException("File exceeds the 256 KiB limit.");
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (buffer.Length <= MaxFileBytes)
        {
            var count = await stream.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, MaxFileBytes + 1 - (int)buffer.Length)), cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            buffer.Write(chunk, 0, count);
        }
        if (buffer.Length > MaxFileBytes) throw new InvalidDataException("File exceeds the 256 KiB limit.");
        try { return Utf8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("File is not valid UTF-8 text.", ex); }
    }

    public Task<IReadOnlyList<string>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var directory = OpenDirectory(path);
        var entries = new List<string>();
        foreach (var item in Directory.EnumerateFileSystemEntries(directory.IoPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= 1000) throw new InvalidDataException("Directory exceeds the 1000-entry limit.");
            entries.Add(Path.GetFileName(item));
        }
        entries.Sort(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<string>>(entries);
    }

    public Task<IReadOnlyList<DirectoryEntry>> ListEntriesAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var directory = OpenDirectory(path);
        var entries = new List<DirectoryEntry>();
        foreach (var item in Directory.EnumerateFileSystemEntries(directory.IoPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= 1000) throw new InvalidDataException("Directory exceeds the 1000-entry limit.");
            var attributes = File.GetAttributes(item);
            entries.Add(new DirectoryEntry(Path.GetFileName(item),
                (attributes & FileAttributes.Directory) != 0, (attributes & FileAttributes.ReparsePoint) != 0));
        }
        entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        return Task.FromResult<IReadOnlyList<DirectoryEntry>>(entries);
    }

    public async Task WriteFileAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        var previous = await ReadOptionalAsync(path, cancellationToken).ConfigureAwait(false);
        await WriteIfUnchangedAsync(path, previous, content, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ReadOptionalAsync(string path, CancellationToken cancellationToken = default)
    {
        try { return await ReadFileAsync(path, cancellationToken).ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
    }

    public async Task WriteIfUnchangedAsync(string path, string? expected, string content, CancellationToken cancellationToken)
    {
        var bytes = Utf8.GetBytes(content);
        if (bytes.Length > MaxFileBytes) throw new InvalidDataException("File exceeds the 256 KiB limit.");
        using var parent = OpenParent(path);
        var name = Path.GetFileName(path);
        var originalMode = await VerifyUnchangedAsync(parent, name, expected, cancellationToken).ConfigureAwait(false);
        using var staging = CreateStagingDirectory(parent);
        var tempPath = Path.Combine(staging.Directory.IoPath, "content");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 8192,
                Options = FileOptions.Asynchronous
            };
            if (OperatingSystem.IsLinux())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = CreateTemporaryFile(tempPath, options))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            var currentMode = await VerifyUnchangedAsync(parent, name, expected, cancellationToken).ConfigureAwait(false);
            if (currentMode != originalMode) throw new IOException("File permissions changed after the preview.");
            if (OperatingSystem.IsLinux() && originalMode is not null)
                File.SetUnixFileMode(tempPath, originalMode.Value);
            cancellationToken.ThrowIfCancellationRequested();
            var destination = Path.Combine(parent.IoPath, name);
            if (OperatingSystem.IsWindows() && expected is not null)
                File.Replace(tempPath, destination, destinationBackupFileName: null);
            else
                File.Move(tempPath, destination, overwrite: expected is not null);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    public async Task<FileFingerprint> FingerprintAsync(string path, CancellationToken cancellationToken)
    {
        using var parent = OpenParent(path);
        await using var stream = OpenRead(parent, Path.GetFileName(path));
        return await FingerprintStreamAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteIfUnchangedAsync(string path, FileFingerprint expected, CancellationToken cancellationToken)
    {
        using var parent = OpenParent(path);
        var name = Path.GetFileName(path);
        await using (var stream = OpenRead(parent, name))
        {
            var actual = await FingerprintStreamAsync(stream, cancellationToken).ConfigureAwait(false);
            if (actual.Length != expected.Length || !actual.Digest.AsSpan().SequenceEqual(expected.Digest))
                throw new IOException("The file changed after the preview; no changes were made.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        File.Delete(Path.Combine(parent.IoPath, name));
    }

    private static async Task<FileFingerprint> FingerprintStreamAsync(FileStream stream, CancellationToken cancellationToken)
    {
        if (stream.Length > MaxDeleteBytes) throw new InvalidDataException("File exceeds the 20 MiB deletion limit.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[8192];
        long length = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            length += count;
            if (length > MaxDeleteBytes) throw new InvalidDataException("File exceeds the 20 MiB deletion limit.");
            hash.AppendData(buffer, 0, count);
        }
        return new FileFingerprint(length, hash.GetHashAndReset());
    }

    private static async Task<UnixFileMode?> VerifyUnchangedAsync(DirectoryLease parent, string name, string? expected, CancellationToken cancellationToken)
    {
        string? actual;
        UnixFileMode? mode = null;
        try
        {
            await using var stream = OpenRead(parent, name);
            actual = await ReadStreamAsync(stream, cancellationToken).ConfigureAwait(false);
            if (OperatingSystem.IsLinux())
                mode = File.GetUnixFileMode($"/proc/self/fd/{stream.SafeFileHandle.DangerousGetHandle().ToInt64()}");
        }
        catch (FileNotFoundException) { actual = null; }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("File is not valid UTF-8 text.", ex); }
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new IOException("The file changed after the preview; no changes were made.");
        return mode;
    }

    private static FileStream CreateTemporaryFile(string path, FileStreamOptions options)
    {
        if (!OperatingSystem.IsWindows()) return new FileStream(path, options);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Could not identify the current Windows user.");
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None,
            8192, FileOptions.Asynchronous, security);
    }

    private static StagingDirectory CreateStagingDirectory(DirectoryLease parent)
    {
        var name = $".greenman-{Guid.NewGuid():N}.tmp";
        var path = Path.Combine(parent.IoPath, name);
        if (OperatingSystem.IsLinux())
        {
            var parentFd = parent.Handles[^1].DangerousGetHandle().ToInt32();
            if (MkdirAt(parentFd, name, 0x1c0) != 0)
                throw new IOException("Could not create a private staging directory.", new Win32Exception(Marshal.GetLastPInvokeError()));
            try
            {
                var handle = LinuxOpen(parentFd, name, 0x10000 | 0x80000, 0x0c);
                try
                {
                    var (uid, mode, _, _) = GetLinuxIdentity(handle);
                    if (uid != GetEffectiveUserId() || (mode & 0x1ff) != 0x1c0)
                        throw new IOException("The staging directory is not private.");
                    return new StagingDirectory(parent, name,
                        new DirectoryLease(Path.Combine(parent.FullPath, name), [handle],
                            $"/proc/self/fd/{handle.DangerousGetHandle().ToInt64()}"));
                }
                catch { handle.Dispose(); throw; }
            }
            catch
            {
                Directory.Delete(path);
                throw;
            }
        }
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("File tools support Linux and Windows.");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Could not identify the current Windows user.");
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(security);
        try
        {
            var directory = OpenDirectory(path);
            try
            {
                var owner = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
                if (!user.Equals(owner)) throw new IOException("The staging directory has an unexpected owner.");
                return new StagingDirectory(parent, name, directory);
            }
            catch { directory.Dispose(); throw; }
        }
        catch { Directory.Delete(path); throw; }
    }

    private static (uint Uid, ushort Mode, ulong Inode, ulong Device) GetLinuxIdentity(SafeFileHandle handle)
    {
        var buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, 0x10b, buffer) != 0)
                throw new IOException("Could not inspect directory.", new Win32Exception(Marshal.GetLastPInvokeError()));
            return (unchecked((uint)Marshal.ReadInt32(buffer, 20)), unchecked((ushort)Marshal.ReadInt16(buffer, 28)),
                unchecked((ulong)Marshal.ReadInt64(buffer, 32)),
                unchecked((ulong)Marshal.ReadInt64(buffer, 136)));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static DirectoryLease OpenParent(string path)
    {
        var full = ValidatePath(path);
        var parent = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(Path.GetFileName(full)))
            throw new InvalidDataException("A file path is required.");
        return OpenDirectory(parent);
    }

    private static string ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("An absolute path is required.");
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() &&
            (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal) ||
             full[Path.GetPathRoot(full)!.Length..].Contains(':')))
            throw new InvalidDataException("Device paths and alternate data streams are not supported.");
        return full;
    }

    private static DirectoryLease OpenDirectory(string path)
    {
        var full = ValidatePath(path);
        if (OperatingSystem.IsLinux())
        {
            var handle = LinuxOpen(-100, full, 0x10000 | 0x80000, 0x04);
            return new DirectoryLease(full, [handle], $"/proc/self/fd/{handle.DangerousGetHandle().ToInt64()}");
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("File tools support Linux and Windows.");

        var parts = new Stack<string>();
        for (var current = full; current is not null; current = Directory.GetParent(current)?.FullName)
            parts.Push(current);
        var handles = new List<SafeFileHandle>();
        try
        {
            foreach (var part in parts)
            {
                var handle = WindowsOpen(part, 0x80, 0x02000000 | 0x00200000);
                handles.Add(handle);
                if (!GetFileInformationByHandle(handle, out var info))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                if ((info.FileAttributes & 0x400) != 0 || (info.FileAttributes & 0x10) == 0)
                    throw new IOException("Symbolic links and reparse points are not supported.");
            }
            return new DirectoryLease(full, handles, full);
        }
        catch
        {
            foreach (var handle in handles) handle.Dispose();
            throw;
        }
    }

    private static FileStream OpenRead(DirectoryLease directory, string name)
    {
        SafeFileHandle handle;
        if (OperatingSystem.IsLinux())
        {
            handle = LinuxOpen(directory.Handles[^1].DangerousGetHandle().ToInt32(), name,
                0x80000 | 0x20000 | 0x800, 0x0c);
            var buffer = Marshal.AllocHGlobal(256);
            try
            {
                if (Statx(handle.DangerousGetHandle().ToInt32(), "", 0x1000, 0x01, buffer) != 0)
                    throw new IOException("Could not inspect file.", new Win32Exception(Marshal.GetLastPInvokeError()));
                if ((Marshal.ReadInt16(buffer, 28) & 0xf000) != 0x8000)
                    throw new IOException("Only regular files are supported.");
            }
            catch { handle.Dispose(); throw; }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        else
        {
            handle = WindowsOpen(Path.Combine(directory.FullPath, name), 0x80000000, 0x00200000);
            if (!GetFileInformationByHandle(handle, out var info))
            {
                handle.Dispose();
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            if ((info.FileAttributes & (0x400 | 0x10)) != 0)
            {
                handle.Dispose();
                throw new IOException("Only regular files without reparse points are supported.");
            }
        }
        return new FileStream(handle, FileAccess.Read, 8192, isAsync: false);
    }

    private static SafeFileHandle LinuxOpen(int directory, string path, ulong flags, ulong resolve)
    {
        var how = new OpenHow { Flags = flags, Resolve = resolve };
        var fd = Syscall(437, directory, path, ref how, (nuint)Marshal.SizeOf<OpenHow>());
        if (fd < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 2) throw new FileNotFoundException("Path not found.", path);
            throw new IOException($"Could not safely open '{path}'.", new Win32Exception(error));
        }
        return new SafeFileHandle(new IntPtr(fd), ownsHandle: true);
    }

    private static SafeFileHandle WindowsOpen(string path, uint access, uint flags)
    {
        var handle = CreateFile(path, access, 0x1 | 0x2, IntPtr.Zero, 3, flags, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error is 2 or 3) throw new FileNotFoundException("Path not found.", path);
            throw new IOException($"Could not safely open '{path}'.", new Win32Exception(error));
        }
        return handle;
    }

    private sealed class DirectoryLease(string fullPath, List<SafeFileHandle> handles, string ioPath) : IDisposable
    {
        public string FullPath { get; } = fullPath;
        public List<SafeFileHandle> Handles { get; } = handles;
        public string IoPath { get; } = ioPath;
        public void Dispose()
        {
            for (var i = Handles.Count - 1; i >= 0; i--) Handles[i].Dispose();
        }
    }

    private sealed class StagingDirectory(DirectoryLease parent, string name, DirectoryLease directory) : IDisposable
    {
        public DirectoryLease Directory { get; } = directory;
        public void Dispose()
        {
            try
            {
                if (OperatingSystem.IsLinux())
                {
                    using var current = LinuxOpen(parent.Handles[^1].DangerousGetHandle().ToInt32(), name,
                        0x10000 | 0x80000, 0x0c);
                    var original = GetLinuxIdentity(Directory.Handles[^1]);
                    var found = GetLinuxIdentity(current);
                    if (original.Inode != found.Inode || original.Device != found.Device)
                        throw new IOException("The staging directory changed before cleanup.");
                }
                Directory.Dispose();
                System.IO.Directory.Delete(Path.Combine(parent.IoPath, name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("The file operation may have completed, but staging cleanup failed.", ex);
            }
            finally { Directory.Dispose(); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenHow { public ulong Flags; public ulong Mode; public ulong Resolve; }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long Syscall(long number, int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref OpenHow how, nuint size);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, IntPtr buffer);
    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAt(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
