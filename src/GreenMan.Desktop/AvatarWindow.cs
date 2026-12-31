using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using GreenMan.Desktop.Controls;

namespace GreenMan.Desktop;

public sealed class AvatarWindow : Window
{
    private readonly TextBlock _error;

    public AvatarWindow(Control avatar, MainViewModel viewModel)
    {
        Title = "Green Man Avatar";
        Width = 440;
        Height = 520;
        MinWidth = 240;
        MinHeight = 240;
        CanResize = true;
        Topmost = true;
        ShowActivated = false;
        Background = new SolidColorBrush(Color.Parse("#001008"));

        _error = new TextBlock
        {
            Foreground = Brushes.White,
            Background = Brushes.Black,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };
        var grid = new Grid { Children = { avatar, _error } };
        var lipSyncStatus = new TextBlock
        {
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.Parse("#B0000000")),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 12, 44),
            TextWrapping = TextWrapping.Wrap
        };
        var textBinding = lipSyncStatus.Bind(TextBlock.TextProperty,
            new Binding(nameof(MainViewModel.AvatarLipSyncStatus)) { Source = viewModel });
        var visibilityBinding = lipSyncStatus.Bind(IsVisibleProperty,
            new Binding(nameof(MainViewModel.HasAvatarLipSyncStatus)) { Source = viewModel });
        Closed += (_, _) => { textBinding.Dispose(); visibilityBinding.Dispose(); };
        grid.Children.Add(lipSyncStatus);
        if (avatar is HologramAvatarControl renderer)
        {
            renderer.PropertyChanged += (_, e) =>
            {
                if (e.Property != HologramAvatarControl.RenderErrorProperty) return;
                if (renderer.RenderError is { } error) ShowRenderingError(error);
                else _error.IsVisible = false;
            };
            var reducedEffects = new CheckBox
            {
                Content = "Reduced effects",
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.Parse("#B0000000")),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(12)
            };
            reducedEffects.IsCheckedChanged += (_, _) => renderer.LowQuality = reducedEffects.IsChecked == true;
            grid.Children.Add(reducedEffects);
        }
        Content = grid;
    }

    public void ShowRenderingError(string message)
    {
        _error.Text = $"Avatar rendering unavailable: {message}";
        _error.IsVisible = true;
    }
}
