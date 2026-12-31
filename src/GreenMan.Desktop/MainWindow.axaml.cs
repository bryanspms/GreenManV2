using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;

namespace GreenMan.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private bool _isDark;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _isDark = _viewModel.ThemeVariant.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        ApplyTheme();
        WireUi();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void ApplyTheme()
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = _isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    private void WireUi()
    {
        var promptInput = this.FindControl<TextBox>("PromptInput");
        var sendButton = this.FindControl<Button>("SendButton");
        var chatModeButton = this.FindControl<Button>("ChatModeButton");
        var assistantModeButton = this.FindControl<Button>("AssistantModeButton");
        var settingsButton = this.FindControl<Button>("SettingsButton");
        var closeSettingsButton = this.FindControl<Button>("CloseSettingsButton");
        var saveSettingsButton = this.FindControl<Button>("SaveSettingsButton");
        var themeButton = this.FindControl<Button>("ThemeButton");
        var settingsPanel = this.FindControl<Border>("SettingsPanel");
        var chatScrollViewer = this.FindControl<ScrollViewer>("ChatScrollViewer");

        if (promptInput is not null)
        {
            promptInput.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    return;
                }

                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    _ = SendAsync();
                }
            };
        }

        if (sendButton is not null)
        {
            sendButton.Click += (_, _) => _ = SendAsync();
        }

        if (chatModeButton is not null)
        {
            chatModeButton.Click += (_, _) => _viewModel.SelectedMode = "Chat";
        }

        if (assistantModeButton is not null)
        {
            assistantModeButton.Click += (_, _) => _viewModel.SelectedMode = "Assistant";
        }

        if (settingsButton is not null && settingsPanel is not null)
        {
            settingsButton.Click += (_, _) => settingsPanel.IsVisible = !settingsPanel.IsVisible;
        }

        if (closeSettingsButton is not null && settingsPanel is not null)
        {
            closeSettingsButton.Click += (_, _) => settingsPanel.IsVisible = false;
        }

        if (saveSettingsButton is not null && settingsPanel is not null)
        {
            saveSettingsButton.Click += async (_, _) =>
            {
                await _viewModel.SaveSettingsAsync();
                settingsPanel.IsVisible = false;
            };
        }

        if (themeButton is not null)
        {
            themeButton.Click += (_, _) =>
            {
                _isDark = !_isDark;
                _viewModel.SetTheme(_isDark ? "Dark" : "Light");
                ApplyTheme();
            };
        }

        _viewModel.PropertyChanged += (_, _) =>
        {
            if (chatScrollViewer is not null)
            {
                Dispatcher.UIThread.Post(() =>
                    chatScrollViewer.Offset = new Vector(0, chatScrollViewer.Extent.Height),
                    DispatcherPriority.Background);
            }
        };
    }

    private async Task SendAsync()
    {
        await _viewModel.SendPromptAsync();
    }
}