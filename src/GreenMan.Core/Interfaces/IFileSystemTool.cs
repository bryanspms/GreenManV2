namespace GreenMan.Core.Interfaces;

public interface IFileSystemTool
{
    Task<string> ReadFileAsync(string path, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default);
    Task WriteFileAsync(string path, string content, CancellationToken cancellationToken = default);
}
