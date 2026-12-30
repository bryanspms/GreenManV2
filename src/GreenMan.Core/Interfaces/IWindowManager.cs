namespace GreenMan.Core.Interfaces;

public record WindowInfo(string Id, string Title, string AppName, bool IsFocused);

public interface IWindowManager
{
    Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken = default);
    Task<bool> FocusWindowAsync(string windowId, CancellationToken cancellationToken = default);
}
