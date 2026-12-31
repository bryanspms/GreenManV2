using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Threading;
using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Platform.Linux;
using GreenMan.Platform.Windows;

namespace GreenMan.Desktop;

public sealed class ChatEntry
{
    public ChatEntry(string role, string content)
    {
        Role = role;
        Content = content;
    }

    public string Role { get; }
    public string Content { get; }
    public bool IsUser => Role == "You";
}

public sealed class UiSettings
{
    public string CloudApiBase { get; set; } = "https://api.openai.com";
    public string PermissionProfile { get; set; } = "Strict";
    public string ThemeVariant { get; set; } = "Light";
}

public sealed class UiSettingsStore
{
    private readonly string _path;

    public UiSettingsStore()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GreenManV2");
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "settings.json");
    }

    public UiSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new UiSettings();
            }

            return JsonSerializer.Deserialize<UiSettings>(
                       File.ReadAllText(_path),
                       new JsonSerializerOptions(JsonSerializerDefaults.Web))
                   ?? new UiSettings();
        }
        catch
        {
            return new UiSettings();
        }
    }

    public void Save(UiSettings settings)
    {
        var json = JsonSerializer.Serialize(
            settings,
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        File.WriteAllText(_path, json);
    }
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly UiSettingsStore _settingsStore = new();
    private readonly ISecretStore _secretStore;
    private readonly OllamaProvider _localProvider = new();
    private readonly ProviderRouter _router = new();
    private readonly ISystemTelemetry _telemetry;
    private readonly DispatcherTimer _telemetryTimer;
    private UiSettings _settings;
    private string _prompt = string.Empty;
    private string _selectedModel = "local:qwen3-vl:4b-instruct";
    private string _selectedMode = "Chat";
    private string _status = "Offline";
    private string _statusColor = "#D92D20";
    private string _cloudApiBase = "https://api.openai.com";
    private string _apiKey = string.Empty;
    private string _searchApiKey = string.Empty;
    private string _permissionProfile = "Strict";
    private string _lastElapsed = "Last: --";
    private string _cpuText = "CPU: --";
    private string _cpuTemperature = "--";
    private string _gpuText = "GPU: --";
    private string _gpuTemperature = "--";
    private OpenAICompatibleProvider? _cloudProvider;

    public MainViewModel()
    {
        _settings = _settingsStore.Load();
        _cloudApiBase = _settings.CloudApiBase;
        _permissionProfile = _settings.PermissionProfile;

        _secretStore = OperatingSystem.IsLinux()
            ? new LinuxSecretStore()
            : OperatingSystem.IsWindows()
                ? new WindowsSecretStore()
                : throw new PlatformNotSupportedException("GreenMan supports Linux and Windows.");

        _telemetry = OperatingSystem.IsLinux()
            ? new LinuxSystemTelemetry()
            : OperatingSystem.IsWindows()
                ? new WindowsSystemTelemetry()
                : throw new PlatformNotSupportedException("System telemetry supports Linux and Windows.");

        _router.Register(ProviderKind.Local, _localProvider);
        Models = [];
        Messages = [];
        Messages.Add(new ChatEntry("Assistant", "Green Man is ready."));

        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5),
        };
        _telemetryTimer.Tick += (_, _) => _ = RefreshTelemetryAsync();

        _ = InitializeAsync();
        _ = RefreshTelemetryAsync();
        _telemetryTimer.Start();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<string> Models { get; }
    public ObservableCollection<ChatEntry> Messages { get; }

    public string Prompt
    {
        get => _prompt;
        set => SetField(ref _prompt, value);
    }

    public string SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (SetField(ref _selectedModel, value))
            {
                UpdateStatusForSelection();
            }
        }
    }

    public string SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (SetField(ref _selectedMode, value))
            {
                OnPropertyChanged(nameof(IsChatMode));
                OnPropertyChanged(nameof(IsAssistantMode));
            }
        }
    }

    public bool IsChatMode => SelectedMode == "Chat";
    public bool IsAssistantMode => SelectedMode == "Assistant";

    public string Status
    {
        get => _status;
        private set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => Status;

    public string StatusColor
    {
        get => _statusColor;
        private set => SetField(ref _statusColor, value);
    }

    public string CloudApiBase
    {
        get => _cloudApiBase;
        set => SetField(ref _cloudApiBase, value);
    }

    public string ApiKey
    {
        get => _apiKey;
        set => SetField(ref _apiKey, value);
    }

    public string SearchApiKey
    {
        get => _searchApiKey;
        set => SetField(ref _searchApiKey, value);
    }

    public string PermissionProfile
    {
        get => _permissionProfile;
        set => SetField(ref _permissionProfile, value);
    }

    public string ThemeVariant => _settings.ThemeVariant;

    public string LastElapsed
    {
        get => _lastElapsed;
        private set => SetField(ref _lastElapsed, value);
    }

    public string CpuText
    {
        get => _cpuText;
        private set => SetField(ref _cpuText, value);
    }

    public string CpuTemperature
    {
        get => _cpuTemperature;
        private set => SetField(ref _cpuTemperature, value);
    }

    public string GpuText
    {
        get => _gpuText;
        private set => SetField(ref _gpuText, value);
    }

    public string GpuTemperature
    {
        get => _gpuTemperature;
        private set => SetField(ref _gpuTemperature, value);
    }

    public async Task InitializeAsync()
    {
        ApiKey = await _secretStore.GetSecretAsync("cloud-api-key") ?? string.Empty;
        SearchApiKey = await _secretStore.GetSecretAsync("search-api-key") ?? string.Empty;

        ConfigureCloudProvider();

        try
        {
            var localModels = await _localProvider.ListModelsAsync();
            foreach (var model in localModels)
            {
                var tagged = ProviderRouter.LocalPrefix + model;
                if (!Models.Contains(tagged))
                {
                    Models.Add(tagged);
                }
            }
        }
        catch
        {
            // Offline is the safest status until a local endpoint is reachable.
        }

        foreach (var model in new[]
                 {
                     "cloud:gpt-4o",
                     "cloud:gpt-4o-mini",
                     "cloud:gemini-2.5-pro",
                     "cloud:claude-3-7-sonnet",
                 })
        {
            Models.Add(model);
        }

        if (!Models.Contains(SelectedModel))
        {
            SelectedModel = Models.FirstOrDefault() ?? "local:qwen3-vl:4b-instruct";
        }

        UpdateStatusForSelection();
    }

    private void ConfigureCloudProvider()
    {
        if (!Uri.TryCreate(_cloudApiBase, UriKind.Absolute, out var cloudUri))
        {
            Status = "Offline";
            StatusColor = "#D92D20";
            return;
        }

        var normalized = cloudUri.AbsoluteUri.TrimEnd('/');
        if (normalized.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^3];
        }
        var baseAddress = new Uri(normalized.TrimEnd('/') + "/");

        _cloudProvider = new OpenAICompatibleProvider(
            baseAddress,
            string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey,
            ProviderKind.Cloud);
        _router.Register(ProviderKind.Cloud, _cloudProvider);
    }

    public async Task SendPromptAsync()
    {
        var prompt = Prompt.Trim();
        if (string.IsNullOrEmpty(prompt))
        {
            return;
        }

        Messages.Add(new ChatEntry("You", prompt));
        Prompt = string.Empty;

        if (!_router.TryResolveProvider(SelectedModel, out _))
        {
            Messages.Add(new ChatEntry("Assistant", "No provider is available for the selected model."));
            Status = "Offline";
            StatusColor = "#D92D20";
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var history = Messages
                .Where(m => m.Role == "You" || m.Role == "Assistant")
                .Select(m => new ChatMessage(m.Role == "You" ? "user" : "assistant", m.Content))
                .ToList();

            var response = await _router.CompleteAsync(
                new LlmRequest(
                    SelectedModel,
                    history,
                    SelectedModel.StartsWith("local:", StringComparison.OrdinalIgnoreCase)
                        ? ProviderKind.Local
                        : ProviderKind.Cloud));

            Messages.Add(new ChatEntry(
                "Assistant",
                string.IsNullOrWhiteSpace(response.Content) ? response.ModelName : response.Content));
            LastElapsed = $"Last: {stopwatch.Elapsed.TotalSeconds:F2}s";
            UpdateStatusForSelection();
        }
        catch (Exception ex)
        {
            Messages.Add(new ChatEntry("Assistant", $"Request failed: {ex.Message}"));
            Status = "Offline";
            StatusColor = "#D92D20";
            LastElapsed = $"Last: {stopwatch.Elapsed.TotalSeconds:F2}s";
        }
    }

    public async Task SaveSettingsAsync()
    {
        _settings.CloudApiBase = CloudApiBase.Trim();
        _settings.PermissionProfile = PermissionProfile;
        _settingsStore.Save(_settings);

        await _secretStore.SetSecretAsync("cloud-api-key", ApiKey);
        await _secretStore.SetSecretAsync("search-api-key", SearchApiKey);
        ConfigureCloudProvider();
    }

    public void SetTheme(string theme)
    {
        _settings.ThemeVariant = theme;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(ThemeVariant));
    }

    private async Task RefreshTelemetryAsync()
    {
        try
        {
            var snapshot = await _telemetry.GetSnapshotAsync();
            CpuText = $"CPU: {snapshot.CpuUsagePercent:F0}%";
            CpuTemperature = snapshot.CpuTemperatureC.HasValue
                ? $"{snapshot.CpuTemperatureC:F0}°C"
                : "--";
            GpuText = snapshot.GpuUsagePercent.HasValue
                ? $"GPU: {snapshot.GpuUsagePercent:F0}%"
                : "GPU: --";
            GpuTemperature = snapshot.GpuTemperatureC.HasValue
                ? $"{snapshot.GpuTemperatureC:F0}°C"
                : "--";
        }
        catch
        {
            CpuText = "CPU: --";
            GpuText = "GPU: --";
        }
    }

    private void UpdateStatusForSelection()
    {
        if (SelectedModel.StartsWith(ProviderRouter.LocalPrefix, StringComparison.OrdinalIgnoreCase))
        {
            Status = "Local";
            StatusColor = "#12B76A";
        }
        else if (SelectedModel.StartsWith(ProviderRouter.CloudPrefix, StringComparison.OrdinalIgnoreCase))
        {
            Status = "Cloud";
            StatusColor = "#2E90FA";
        }
        else
        {
            Status = "Offline";
            StatusColor = "#D92D20";
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

}
