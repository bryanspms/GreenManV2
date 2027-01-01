using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace GreenMan.Desktop;

/// <summary>The live camera preview. Closing it turns video off.</summary>
public sealed class CameraPreviewWindow : Window
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private int _pending;
    private bool _closed;

    public CameraPreviewWindow(MainViewModel viewModel)
    {
        Title = "Green Man Camera";
        Width = 640;
        Height = 360;
        MinWidth = 240;
        MinHeight = 160;
        ShowActivated = false;
        Background = Brushes.Black;
        var waiting = new TextBlock
        {
            Text = "Starting camera...",
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Content = new Grid { Children = { waiting, _image } };
        viewModel.CameraFrame += ShowFrame;
        Closed += (_, _) =>
        {
            _closed = true;
            viewModel.CameraFrame -= ShowFrame;
            var last = _image.Source as Bitmap;
            _image.Source = null;
            last?.Dispose();
        };
    }

    private void ShowFrame(byte[] jpeg)
    {
        // Drop frames while the UI thread is still busy with the previous one.
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        Bitmap bitmap;
        try { bitmap = new Bitmap(new MemoryStream(jpeg)); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            Volatile.Write(ref _pending, 0); // A damaged frame is simply skipped.
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _pending, 0);
            if (_closed)
            {
                bitmap.Dispose();
                return;
            }
            var previous = _image.Source as Bitmap;
            _image.Source = bitmap;
            previous?.Dispose();
        });
    }
}
