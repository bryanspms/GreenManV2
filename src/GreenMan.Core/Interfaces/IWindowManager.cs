namespace GreenMan.Core.Interfaces;

public record WindowInfo(string Id, string Title, string AppName, bool IsFocused, int? ProcessId = null);

public interface IWindowManager
{
    Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken = default);
    Task<bool> FocusWindowAsync(string windowId, CancellationToken cancellationToken = default);
    Task<bool> MoveWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken = default);
    Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken = default);
}
