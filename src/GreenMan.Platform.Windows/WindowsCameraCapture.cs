using FlashCap;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Video;
using SkiaSharp;

namespace GreenMan.Platform.Windows;

/// <summary>DirectShow capture; frames are re-encoded to the shared size and quality.</summary>
public sealed class WindowsCameraCapture(ICameraCatalog? catalog = null) : ICameraCapture
{
    private readonly ICameraCatalog _catalog = catalog ?? new WindowsCameraCatalog();

    public async Task<ICameraSession> StartAsync(string? deviceId, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows cameras require Windows.");
        var devices = new CaptureDevices().EnumerateDescriptors()
            .Where(device => device.DeviceType == DeviceTypes.DirectShow && device.Characteristics.Any(IsSupported))
            .ToList();
        CaptureDeviceDescriptor descriptor;
        if (deviceId is null)
            descriptor = devices.FirstOrDefault() ?? throw new IOException("No camera was detected.");
        else
        {
            var cameras = await _catalog.ListCamerasAsync(cancellationToken).ConfigureAwait(false);
            var selected = cameras.FirstOrDefault(camera => camera.Id == deviceId);
            // DirectShow device paths spell the plug-and-play ID with '#' instead of '\'.
            var path = deviceId.Replace('\\', '#');
            descriptor = (selected is null ? null :
                    devices.FirstOrDefault(device => device.Identity.ToString()!.Contains(path, StringComparison.OrdinalIgnoreCase)))
                ?? throw new IOException("The selected camera is unavailable. Reconnect it or choose another in Settings.");
        }

        // The smallest format at least as wide as needed, preferring compressed video.
        var format = descriptor.Characteristics.Where(IsSupported)
            .OrderBy(c => c.Width < CameraSession.MaxWidth)
            .ThenBy(c => c.Width < CameraSession.MaxWidth ? -c.Width : c.Width)
            .ThenBy(c => c.PixelFormat != PixelFormats.JPEG)
            .First();
        var session = new Session();
        try
        {
            await session.OpenAsync(descriptor, format, cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            session.Dispose();
            throw new IOException($"The camera could not be opened; another application may be using it: {ex.Message}", ex);
        }
        catch
        {
            session.Dispose();
            throw;
        }

        static bool IsSupported(VideoCharacteristics c) => c.PixelFormat != PixelFormats.Unknown;
    }

    private sealed class Session : CameraSession
    {
        private CaptureDevice? _device;
        private long _lastFrame;
        private int _encoding;

        public async Task OpenAsync(CaptureDeviceDescriptor descriptor, VideoCharacteristics format, CancellationToken cancellationToken)
        {
            _device = await descriptor.OpenAsync(format, OnFrame, cancellationToken).ConfigureAwait(false);
            await _device.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        private void OnFrame(PixelBufferScope scope)
        {
            // About 15 frames a second; drop frames that arrive while one is still being encoded.
            if (Environment.TickCount64 - _lastFrame < 66 || Interlocked.Exchange(ref _encoding, 1) != 0) return;
            try
            {
                _lastFrame = Environment.TickCount64;
                using var bitmap = SKBitmap.Decode(scope.Buffer.CopyImage());
                if (bitmap is null) return;
                var width = Math.Min(bitmap.Width, MaxWidth);
                var height = Math.Max(1, bitmap.Height * width / bitmap.Width);
                using var resized = width == bitmap.Width ? null
                    : bitmap.Resize(new SKImageInfo(width, height), SKFilterQuality.Medium);
                using var image = SKImage.FromBitmap(resized ?? bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
                Publish(data.ToArray());
            }
            finally { Volatile.Write(ref _encoding, 0); }
        }

        protected override void Release()
        {
            if (_device is not { } device) return;
            // Off the calling thread, so the UI thread cannot deadlock with the capture callback.
            Task.Run(async () =>
            {
                await device.StopAsync().ConfigureAwait(false);
                await device.DisposeAsync().ConfigureAwait(false);
            }).Wait(TimeSpan.FromSeconds(3));
        }
    }
}
