using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace GreenMan.Desktop;

public partial class MainWindow : Window
{
    private ModelDropdown? _modelDropdown;
    private ModeToggle? _modeToggle;
    private StatusIndicator? _statusIndicator;
    private SettingsPanel? _settingsPanel;
    private TelemetryStatusBar? _telemetryStatusBar;

    public MainWindow()
    {
        InitializeComponent();
        SetupTheme();
        SetupPromptInput();
        SetupUIComponents();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private static void SetupTheme()
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        }
    }

    private void SetupPromptInput()
    {
        var promptInput = this.FindControl<TextBox>("PromptInput");
        if (promptInput is null)
        {
            return;
        }

        promptInput.KeyDown += (sender, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                // Let TextBox insert a newline naturally
                return;
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SendPrompt(promptInput.Text ?? string.Empty);
                promptInput.Text = string.Empty;
            }
        };
    }

    private void SetupUIComponents()
    {
        _modelDropdown = this.FindControl<ModelDropdown>("ModelDropdown");
        _modeToggle = this.FindControl<ModeToggle>("ModeToggle");
        _statusIndicator = this.FindControl<StatusIndicator>("StatusIndicator");
        _settingsPanel = this.FindControl<SettingsPanel>("SettingsPanel");
        _telemetryStatusBar = this.FindControl<TelemetryStatusBar>("TelemetryStatusBar");

        if (_modelDropdown is not null)
        {
            _modelDropdown.SelectedModel = "default";
            _modelDropdown.SelectedType = "Local";
            _modelDropdown.UpdateUI();
        }

        if (_modeToggle is not null)
        {
            _modeToggle.SelectedMode = "Chat";
            _modeToggle.UpdateUI();
        }

        if (_statusIndicator is not null)
        {
            _statusIndicator.Status = "Local";
            _statusIndicator.UpdateStatus("Local");
        }

        if (_settingsPanel is not null)
        {
            _settingsPanel.CloudApiBase = "https://api.greenman.ai";
            _settingsPanel.ApiKey = "";
            _settingsPanel.SearchApiKey = "";
            _settingsPanel.PermissionProfile = "Strict";
            _settingsPanel.UpdateSettings();
        }

        _telemetryStatusBar?.UpdateTelemetry();
    }

    private static void SendPrompt(string prompt)
    {
        System.Diagnostics.Debug.WriteLine("Sending prompt: " + prompt);
    }
}