using GreenMan.Core.Orchestration;
using Xunit;

namespace GreenMan.Core.Tests;

public class SafeLocalFileSystemTests
{
    [Fact]
    public async Task WritesAtomicallyAndRejectsChangedFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-files-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "test.txt");
        try
        {
            var files = new SafeLocalFileSystem();
            await files.WriteFileAsync(file, "first\n");
            Assert.Equal("first\n", await files.ReadFileAsync(file));
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Equal(["test.txt"], await files.ListDirectoryAsync(directory));
            await Assert.ThrowsAsync<IOException>(() => files.WriteIfUnchangedAsync(file, "different", "second", default));
            Assert.Equal("first\n", await files.ReadFileAsync(file));
            await files.WriteIfUnchangedAsync(file, "first\n", "second", default);
            Assert.Equal("second", await files.ReadFileAsync(file));
            if (OperatingSystem.IsLinux())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            var fingerprint = await files.FingerprintAsync(file, default);
            await files.DeleteIfUnchangedAsync(file, fingerprint, default);
            Assert.False(File.Exists(file));
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task RejectsSymbolicLinksInFilesAndParentDirectories()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Path.Combine(Path.GetTempPath(), "greenman-files-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "target.txt");
        var link = Path.Combine(directory, "link.txt");
        var parentLink = Path.Combine(directory, "linked-dir");
        try
        {
            await File.WriteAllTextAsync(target, "original");
            File.CreateSymbolicLink(link, target);
            Directory.CreateSymbolicLink(parentLink, directory);
            var files = new SafeLocalFileSystem();
            await Assert.ThrowsAsync<IOException>(() => files.ReadFileAsync(link));
            await Assert.ThrowsAsync<IOException>(() => files.WriteFileAsync(link, "modified"));
            await Assert.ThrowsAsync<IOException>(() => files.ReadFileAsync(Path.Combine(parentLink, "target.txt")));
            Assert.Equal("original", await File.ReadAllTextAsync(target));
        }
        finally
        {
            File.Delete(link);
            Directory.Delete(parentLink);
            File.Delete(target);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task BinaryDeleteRejectsChangesAndCleansUp()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-files-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "binary");
        try
        {
            var files = new SafeLocalFileSystem();
            await File.WriteAllBytesAsync(file, [0xff, 0x00, 0xfe]);
            var fingerprint = await files.FingerprintAsync(file, default);
            await File.WriteAllBytesAsync(file, [0xfe, 0x00, 0xff]);
            await Assert.ThrowsAsync<IOException>(() => files.DeleteIfUnchangedAsync(file, fingerprint, default));
            Assert.Equal(new byte[] { 0xfe, 0x00, 0xff }, await File.ReadAllBytesAsync(file));
            fingerprint = await files.FingerprintAsync(file, default);
            await files.DeleteIfUnchangedAsync(file, fingerprint, default);
            Assert.Empty(Directory.GetFileSystemEntries(directory));
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(directory);
        }
    }
}
