using System.ComponentModel;
using System.Runtime.InteropServices;
using GreenMan.Core.Interfaces;
using SkiaSharp;

namespace GreenMan.Platform.Windows;

public sealed class WindowsScreenCapture : IScreenCapture
{
    public Task<ChatImage> CaptureAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows screen capture requires Windows.");
        cancellationToken.ThrowIfCancellationRequested();
        var x = GetSystemMetrics(76);
        var y = GetSystemMetrics(77);
        var width = GetSystemMetrics(78);
        var height = GetSystemMetrics(79);
        if (width <= 0 || height <= 0 || (long)width * height > 32_000_000)
            throw new InvalidOperationException("The desktop dimensions are invalid or exceed the screen capture limit.");

        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw Error("Could not access the desktop.");
        IntPtr memory = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == IntPtr.Zero) throw Error("Could not create a capture device.");
            bitmap = CreateCompatibleBitmap(screen, width, height);
            if (bitmap == IntPtr.Zero) throw Error("Could not create a capture bitmap.");
            previous = SelectObject(memory, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw Error("Could not select the capture bitmap.");
            if (!BitBlt(memory, 0, 0, width, height, screen, x, y, 0x40CC0020))
                throw Error("Could not capture the desktop.");
            SelectObject(memory, previous);
            previous = IntPtr.Zero;
            cancellationToken.ThrowIfCancellationRequested();

            var header = new BitmapInfo
            {
                Size = (uint)Marshal.SizeOf<BitmapInfo>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32
            };
            using var image = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            var pixels = image.GetPixels();
            if (pixels == IntPtr.Zero) throw new IOException("Could not allocate the capture bitmap.");
            if (GetDIBits(screen, bitmap, 0, (uint)height, pixels, ref header, 0) != height)
                throw Error("Could not read the capture bitmap.");
            cancellationToken.ThrowIfCancellationRequested();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new IOException("Could not encode the captured image.");
            if (data.Size > 20 * 1024 * 1024) throw new InvalidDataException("Screenshot exceeds the 20 MiB limit.");
            return Task.FromResult(new ChatImage("image/png", Convert.ToBase64String(data.ToArray())));
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static IOException Error(string message) => new(message, new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, IntPtr bits, ref BitmapInfo info, uint usage);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
}
