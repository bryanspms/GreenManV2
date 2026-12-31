using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using GreenMan.Core.Interfaces;

namespace GreenMan.Platform.Windows;

public sealed class Win32WindowManager : IWindowManager
{
    public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        var windows = new List<WindowInfo>();
        var foreground = GetForegroundWindow();
        bool Callback(IntPtr window, IntPtr _)
        {
            if (cancellationToken.IsCancellationRequested) return false;
            if (!IsWindowVisible(window)) return true;
            var title = new StringBuilder(Math.Max(1, GetWindowTextLength(window) + 1));
            GetWindowText(window, title, title.Capacity);
            if (title.Length == 0) return true;
            GetWindowThreadProcessId(window, out var processId);
            string appName;
            try
            {
                using var process = Process.GetProcessById((int)processId);
                appName = process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                appName = $"PID {processId}";
            }
            windows.Add(new WindowInfo(window.ToInt64().ToString(CultureInfo.InvariantCulture), title.ToString(), appName,
                window == foreground, (int)processId));
            return true;
        }
        if (!EnumWindows(Callback, IntPtr.Zero))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not enumerate windows.");
        }
        return Task.FromResult<IReadOnlyList<WindowInfo>>(windows);
    }

    public Task<bool> FocusWindowAsync(string windowId, CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(SetForegroundWindow(ParseWindow(windowId)));
    }

    public Task<bool> MoveWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Window dimensions must be positive.");
        return Task.FromResult(MoveWindow(ParseWindow(windowId), x, y, width, height, true));
    }

    public Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken = default)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(PostMessage(ParseWindow(windowId), 0x0010, IntPtr.Zero, IntPtr.Zero));
    }

    private static IntPtr ParseWindow(string id)
    {
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
            throw new ArgumentException("Invalid window id.", nameof(id));
        return new IntPtr(value);
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Win32 window management requires Windows.");
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, [MarshalAs(UnmanagedType.Bool)] bool repaint);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
