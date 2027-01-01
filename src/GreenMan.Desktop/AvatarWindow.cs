using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using System.ComponentModel;
using GreenMan.Core.Audio;
using GreenMan.Desktop.Controls;

namespace GreenMan.Desktop;

public sealed class AvatarWindow : Window
{
    private readonly TextBlock _error;
    private readonly HologramAvatarControl? _avatarRenderer;

    public AvatarWindow(Control avatar, MainViewModel viewModel)
    {
        _avatarRenderer = avatar as HologramAvatarControl;
        TrackMouseActivity(this, RecordMouseActivity);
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
        var overlay = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(overlay);
        var captionPanel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0),
            Spacing = 4
        };
        var lipSyncStatus = new TextBlock
        {
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.Parse("#B0000000")),
            HorizontalAlignment = HorizontalAlignment.Left,
            TextWrapping = TextWrapping.Wrap
        };
        var textBinding = lipSyncStatus.Bind(TextBlock.TextProperty,
            new Binding(nameof(MainViewModel.AvatarLipSyncStatus)) { Source = viewModel });
        var visibilityBinding = lipSyncStatus.Bind(IsVisibleProperty,
            new Binding(nameof(MainViewModel.HasAvatarLipSyncStatus)) { Source = viewModel });
        captionPanel.Children.Add(lipSyncStatus);
        var subtitleText = new TextBlock
        {
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 17,
            TextAlignment = TextAlignment.Center
        };
        var subtitleStatus = new TextBlock
        {
            Text = "Word highlighting is approximate",
            Foreground = Brushes.LightGray,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var subtitlePanel = new StackPanel { Children = { subtitleText, subtitleStatus } };
        var subtitleBackground = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#D0000000")),
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(4),
            Child = subtitlePanel
        };
        captionPanel.Children.Add(subtitleBackground);
        void UpdateSubtitle()
        {
            var subtitle = viewModel.AvatarSubtitle;
            subtitleBackground.IsVisible = subtitle is not null;
            subtitleStatus.IsVisible = subtitle?.IsApproximate == true;
            subtitleText.Inlines!.Clear();
            if (subtitle is null) return;
            subtitleText.Inlines.Add(new Run(subtitle.Before));
            subtitleText.Inlines.Add(new Run(subtitle.Current) { Foreground = Brushes.Yellow, FontWeight = FontWeight.Bold });
            subtitleText.Inlines.Add(new Run(subtitle.After));
        }
        void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.AvatarSubtitle)) UpdateSubtitle();
        }
        viewModel.PropertyChanged += OnViewModelChanged;
        UpdateSubtitle();
        Closed += (_, _) =>
        {
            textBinding.Dispose();
            visibilityBinding.Dispose();
            viewModel.PropertyChanged -= OnViewModelChanged;
        };
        var captionScroll = new ScrollViewer
        {
            Name = "SubtitleScrollViewer",
            Content = captionPanel,
            VerticalAlignment = VerticalAlignment.Bottom,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(captionScroll, 1);
        overlay.Children.Add(captionScroll);
        var speedLabel = new TextBlock { Foreground = Brushes.White };
        speedLabel.Bind(TextBlock.TextProperty, new Binding(nameof(MainViewModel.VoiceSpeedLabel)) { Source = viewModel });
        var speedSlider = new Slider
        {
            Name = "VoiceSpeedSlider",
            Minimum = SpeechSpeed.Minimum,
            Maximum = SpeechSpeed.Maximum,
            TickFrequency = 0.1,
            SmallChange = 0.1,
            LargeChange = 0.2,
            IsSnapToTickEnabled = true
        };
        AutomationProperties.SetName(speedSlider, "Voice speed");
        ToolTip.SetTip(speedSlider, "Changes take effect on the next spoken response.");
        speedSlider.Bind(Slider.ValueProperty, new Binding(nameof(MainViewModel.VoiceSpeed))
        {
            Source = viewModel,
            Mode = BindingMode.TwoWay
        });
        speedSlider.Bind(IsEnabledProperty, new Binding(nameof(MainViewModel.CanAdjustVoiceSpeed)) { Source = viewModel });
        var speedStatus = new TextBlock { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        speedStatus.Bind(TextBlock.TextProperty, new Binding(nameof(MainViewModel.VoiceSpeedStatus)) { Source = viewModel });
        var speedPanel = new Border
        {
            Name = "VoiceSpeedPanel",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12),
            Padding = new Thickness(8, 4),
            Background = new SolidColorBrush(Color.Parse("#B0000000")),
            CornerRadius = new CornerRadius(4),
            Child = new StackPanel { Children = { speedLabel, speedSlider, speedStatus } }
        };
        speedPanel.Bind(IsVisibleProperty, new Binding(nameof(IsPointerOver)) { Source = this });
        overlay.Children.Add(speedPanel);
        var footer = new Grid { MinHeight = 44 };
        Grid.SetRow(footer, 2);
        overlay.Children.Add(footer);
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
            footer.Children.Add(reducedEffects);
        }
        Content = grid;
    }

    public void ShowRenderingError(string message)
    {
        _error.Text = $"Avatar rendering unavailable: {message}";
        _error.IsVisible = true;
    }

    internal void RecordMouseActivity() => _avatarRenderer?.RecordMouseActivity();

    internal static void TrackMouseActivity(Window window, Action onActivity)
    {
        void OnPointerActivity(object? sender, PointerEventArgs e)
        {
            if (e.Pointer.Type == PointerType.Mouse) onActivity();
        }
        window.AddHandler(PointerMovedEvent, OnPointerActivity, RoutingStrategies.Tunnel, true);
        window.AddHandler(PointerPressedEvent, OnPointerActivity, RoutingStrategies.Tunnel, true);
        window.AddHandler(PointerReleasedEvent, OnPointerActivity, RoutingStrategies.Tunnel, true);
        window.AddHandler(PointerWheelChangedEvent, OnPointerActivity, RoutingStrategies.Tunnel, true);
    }
}
