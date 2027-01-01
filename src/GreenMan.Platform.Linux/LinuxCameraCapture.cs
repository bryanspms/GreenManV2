using System.ComponentModel;
using System.Diagnostics;
using GreenMan.Core.Audio;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Video;

namespace GreenMan.Platform.Linux;

public sealed class LinuxCameraCapture(ICameraCatalog? catalog = null, string executableName = "gst-launch-1.0") : ICameraCapture
{
    private readonly ICameraCatalog _catalog = catalog ?? new LinuxCameraCatalog();

    public async Task<ICameraSession> StartAsync(string? deviceId, CancellationToken cancellationToken = default)
    {
        var executable = AudioProcess.FindExecutable(executableName)
            ?? throw new InvalidOperationException("Install gstreamer1.0-tools and gstreamer1.0-plugins-good to use the camera.");
        var cameras = await _catalog.ListCamerasAsync(cancellationToken).ConfigureAwait(false);
        if (deviceId is null)
            deviceId = cameras.Count > 0 ? cameras[0].Id : throw new IOException("No camera was detected.");
        else if (cameras.All(camera => camera.Id != deviceId))
            throw new IOException("The selected camera is unavailable. Reconnect it or choose another in Settings.");
        cancellationToken.ThrowIfCancellationRequested();
        return new Session(executable, deviceId);
    }

    private sealed class Session : CameraSession
    {
        private readonly Process _process;

        public Session(string executable, string device)
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            // decodebin accepts both compressed (MJPEG) and raw webcams.
            foreach (var argument in new[]
            {
                "-q", "v4l2src", $"device={device}", "!", "decodebin", "!",
                "videorate", "drop-only=true", "max-rate=15", "!", "videoconvert", "!", "videoscale", "!",
                $"video/x-raw,width=[1,{MaxWidth}],pixel-aspect-ratio=1/1", "!",
                "jpegenc", $"quality={JpegQuality}", "!", "fdsink", "fd=1"
            })
                startInfo.ArgumentList.Add(argument);
            _process = new Process { StartInfo = startInfo };
            try { if (!_process.Start()) throw new IOException("Could not start the camera stream."); }
            catch (Win32Exception ex) { throw new IOException($"Could not start the camera stream: {ex.Message}", ex); }
            _ = ReadAsync(_process.StandardOutput.BaseStream, AudioProcess.ReadBoundedAsync(_process.StandardError));
        }

        private async Task ReadAsync(Stream output, Task<string> errors)
        {
            try
            {
                var splitter = new JpegStreamSplitter();
                var buffer = new byte[65536];
                int count;
                while ((count = await output.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                    splitter.Add(buffer.AsSpan(0, count), Publish);
                var error = await errors.ConfigureAwait(false);
                Fail(error.Contains("busy", StringComparison.OrdinalIgnoreCase)
                    ? "The camera is in use by another application."
                    : $"The camera stopped: {(string.IsNullOrWhiteSpace(error) ? "no more video." : error.Trim())}");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or InvalidOperationException)
            {
                Fail($"The camera stopped: {ex.Message}");
            }
        }

        protected override void Release()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            _process.Dispose();
        }
    }
}
