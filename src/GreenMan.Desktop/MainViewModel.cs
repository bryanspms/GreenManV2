using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Threading;
using GreenMan.Core.AI;
using GreenMan.Core.Documents;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Orchestration;
using GreenMan.Platform.Linux;
using GreenMan.Platform.Windows;

namespace GreenMan.Desktop;

public sealed class ChatEntry : INotifyPropertyChanged
{
    private string _content;

    public ChatEntry(string role, string content, ChatMessage? message = null, bool includeInHistory = true)
    {
        Role = role;
        _content = content;
        Message = message;
        IncludeInHistory = includeInHistory;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Role { get; }
    public string Content
    {
        get => _content;
        set
        {
            if (_content == value) return;
            _content = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Content)));
        }
    }
    public ChatMessage? Message { get; set; }
    public bool IncludeInHistory { get; set; }
    public bool IsUser => Role == "You";
}

public sealed class UiSettings
{
    public string CloudApiBase { get; set; } = "https://api.openai.com";
    public string PermissionProfile { get; set; } = "Strict";
    public string ThemeVariant { get; set; } = "Light";
    public string? WorkspacePath { get; set; }
}

public sealed class UiSettingsStore
{
    private readonly string _path;

    public UiSettingsStore(string? directory = null)
    {
        directory ??= Path.Combine(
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

    public string DatasetPath => Path.Combine(Path.GetDirectoryName(_path)!, "dataset.jsonl");
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly UiSettingsStore _settingsStore;
    private readonly IDocumentReaderService _documentReader = new DocumentReaderService();
    private readonly ISecretStore _secretStore;
    private readonly OllamaProvider _localProvider = new();
    private readonly ProviderRouter _router;
    private readonly ISystemTelemetry _telemetry;
    private readonly IScreenCapture _screenCapture;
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
    private string _tokenRate = "Speed: -- tk/s";
    private bool _isSending;
    private CancellationTokenSource? _sendCancellation;
    private TaskCompletionSource<bool>? _approval;
    private string _approvalText = string.Empty;
    private bool _recordApprovedActions;
    private string _cpuText = "CPU: --";
    private string _cpuTemperature = "--";
    private string _gpuText = "GPU: --";
    private string _gpuTemperature = "--";
    private OpenAICompatibleProvider? _cloudProvider;

    public MainViewModel(UiSettingsStore? settingsStore = null, bool startBackground = true, ProviderRouter? router = null,
        IScreenCapture? screenCapture = null)
    {
        _router = router ?? new ProviderRouter();
        _settingsStore = settingsStore ?? new UiSettingsStore();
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
        _screenCapture = screenCapture ?? (OperatingSystem.IsLinux()
            ? new PortalScreenCapture()
            : new WindowsScreenCapture());

        if (router is null)
            _router.Register(ProviderKind.Local, _localProvider);
        Models = [];
        Messages = [];
        Messages.Add(new ChatEntry("Assistant", "Green Man is ready."));

        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5),
        };
        _telemetryTimer.Tick += (_, _) => _ = RefreshTelemetryAsync();

        if (startBackground)
        {
            _ = InitializeAsync();
            _ = RefreshTelemetryAsync();
            _telemetryTimer.Start();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<string> Models { get; }
    public ObservableCollection<ChatEntry> Messages { get; }
    public ObservableCollection<DocumentReadResult> Attachments { get; } = [];
    public string WorkspaceLabel => string.IsNullOrEmpty(_settings.WorkspacePath)
        ? "Choose workspace" : _settings.WorkspacePath;

    public void SetWorkspace(string path)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Workspace not found: {path}");
        _settings.WorkspacePath = path;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(WorkspaceLabel));
    }

    public async Task AttachFileAsync(string path)
    {
        Attachments.Add(await _documentReader.ReadAsync(path));
    }

    public void AttachImage(byte[] bytes, string mediaType)
    {
        if (bytes.Length > DocumentReaderService.MaxFileBytes)
            throw new InvalidDataException("Image exceeds the 20 MB attachment limit.");
        Attachments.Add(new DocumentReadResult("Pasted image", Convert.ToBase64String(bytes), mediaType));
    }

    public void ReportAttachmentError(string message) => Messages.Add(new ChatEntry("System", message));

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

    public string TokenRate
    {
        get => _tokenRate;
        private set => SetField(ref _tokenRate, value);
    }

    public bool IsSending
    {
        get => _isSending;
        private set
        {
            if (SetField(ref _isSending, value))
                OnPropertyChanged(nameof(CanSend));
        }
    }

    public bool CanSend => !IsSending;

    public bool RecordApprovedActions
    {
        get => _recordApprovedActions;
        set => SetField(ref _recordApprovedActions, value);
    }
    public string RecordTooltip => $"Save approved actions to {_settingsStore.DatasetPath}. Redaction is best-effort and may miss sensitive information.";

    public bool IsApprovalVisible => _approval is not null;
    public string ApprovalText
    {
        get => _approvalText;
        private set => SetField(ref _approvalText, value);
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
        if (IsSending) return;
        var prompt = Prompt.Trim();
        if (string.IsNullOrEmpty(prompt) && Attachments.Count == 0)
        {
            return;
        }

        var attachments = Attachments.ToArray();
        var message = AttachmentMessageBuilder.Create(prompt, attachments);
        var display = prompt + (attachments.Length == 0 ? "" : "\n" + string.Join(", ", attachments.Select(a => a.FileName)));
        Messages.Add(new ChatEntry("You", display, message));
        Attachments.Clear();
        Prompt = string.Empty;

        var selectedModel = SelectedModel;
        if (!_router.TryResolveProvider(selectedModel, out _))
        {
            Messages.Add(new ChatEntry("Assistant", "No provider is available for the selected model."));
            Status = "Offline";
            StatusColor = "#D92D20";
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        using var cancellation = new CancellationTokenSource();
        _sendCancellation = cancellation;
        IsSending = true;
        TokenRate = "Speed: -- tk/s";
        var activity = new ChatEntry("Activity", "Waiting for the model...", includeInHistory: false);
        Messages.Add(activity);
        ChatEntry? currentSegment = null;
        ChatEntry? firstAnswer = null;
        ChatStreamKind? previousKind = null;
        try
        {
            var history = Messages
                .Where(m => m.IncludeInHistory && (m.Role == "You" || m.Role == "Assistant"))
                .Select(m => m.Message ?? new ChatMessage(m.Role == "You" ? "user" : "assistant", m.Content))
                .ToList();

            if (IsAssistantMode)
            {
                history.Insert(0, new ChatMessage("system",
                    _settings.WorkspacePath is null
                        ? "No workspace is selected. File tools require absolute paths and approval outside a workspace."
                        : "A workspace is selected. Relative file paths are resolved within it; use '.' to list its root. " +
                          "Use tool results to determine whether actions succeeded, and request approval where required."));
                using var web = new WebSearchService(SearchApiKey);
                var orchestrator = new AssistantOrchestrator(_router,
                    new CompositeToolExecutor(
                        new ShellToolExecutor(new ShellExecutor(), _settings.WorkspacePath),
                        new WebToolExecutor(web),
                        new FileSystemToolExecutor(new SafeLocalFileSystem(), _settings.WorkspacePath,
                            PermissionProfile == "Workspace-Auto" ? GreenMan.Core.Models.PermissionMode.WorkspaceAuto : GreenMan.Core.Models.PermissionMode.Strict),
                        new ScreenCaptureToolExecutor(_screenCapture),
                        new WindowToolExecutor(OperatingSystem.IsLinux()
                            ? new GnomeDBusWindowManager()
                            : new Win32WindowManager())));
                var sequenceId = Guid.NewGuid().ToString("N");
                var recorder = RecordApprovedActions ? new ApprovedActionRecorder(_settingsStore.DatasetPath) : null;
                ChatEntry? assistantSegment = null;
                ChatEntry? assistantFirstAnswer = null;
                ChatStreamKind? assistantPreviousKind = null;
                GreenMan.Core.Models.ToolCallCompletion? finalCompletion = null;
                var answer = await orchestrator.RunAsync(
                    new LlmRequest(selectedModel, history),
                    (preview, token) => RequestApprovalAsync(preview, selectedModel, recorder is not null, token),
                    async text => await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        activity.Content = text;
                        if (text == "Waiting for the model...")
                        {
                            assistantSegment = null;
                            assistantFirstAnswer = null;
                            assistantPreviousKind = null;
                        }
                        if (text.StartsWith("Model:", StringComparison.Ordinal) ||
                            text.StartsWith("Tool ", StringComparison.Ordinal))
                            Messages.Add(new ChatEntry("Activity", text, includeInHistory: false));
                    }),
                    recorder is null ? null : (step, call, approval, result, token) =>
                        recorder.AppendAsync(sequenceId, step, selectedModel, call, approval, result, token),
                    async update => await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (assistantPreviousKind != update.Kind)
                        {
                            assistantSegment = new ChatEntry(
                                update.Kind == ChatStreamKind.Thinking ? "Thinking" : "Assistant",
                                string.Empty, includeInHistory: false);
                            Messages.Add(assistantSegment);
                            assistantPreviousKind = update.Kind;
                            if (update.Kind == ChatStreamKind.Content)
                                assistantFirstAnswer ??= assistantSegment;
                        }
                        assistantSegment!.Content += update.Text;
                        activity.Content = update.Kind == ChatStreamKind.Thinking ? "Model is thinking..." : "Receiving response...";
                    }),
                    completion => { finalCompletion = completion; return Task.CompletedTask; },
                    cancellationToken: cancellation.Token);
                if (string.IsNullOrWhiteSpace(answer))
                    throw new InvalidDataException("The model returned no response text.");
                if (assistantFirstAnswer is not null)
                {
                    assistantFirstAnswer.Message = new ChatMessage("assistant", answer);
                    assistantFirstAnswer.IncludeInHistory = true;
                }
                else
                    Messages.Add(new ChatEntry("Assistant", answer));
                activity.Content = "Response complete.";
                LastElapsed = $"Last: {stopwatch.Elapsed.TotalSeconds:F2}s";
                TokenRate = finalCompletion?.TokensPerSecond is double assistantRate
                    ? $"Speed: {(finalCompletion.IsTokenRateEstimated ? "~" : "")}{assistantRate:F1} tk/s"
                    : "Speed: -- tk/s";
                UpdateStatusForSelection();
                return;
            }

            var response = await _router.CompleteStreamingAsync(
                new LlmRequest(
                    selectedModel,
                    history,
                    selectedModel.StartsWith("local:", StringComparison.OrdinalIgnoreCase)
                        ? ProviderKind.Local
                        : ProviderKind.Cloud),
                async update => await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (previousKind != update.Kind)
                    {
                        currentSegment = new ChatEntry(
                            update.Kind == ChatStreamKind.Thinking ? "Thinking" : "Assistant",
                            string.Empty, includeInHistory: false);
                        Messages.Add(currentSegment);
                        previousKind = update.Kind;
                        if (update.Kind == ChatStreamKind.Content)
                            firstAnswer ??= currentSegment;
                    }
                    currentSegment!.Content += update.Text;
                    activity.Content = update.Kind == ChatStreamKind.Thinking ? "Model is thinking..." : "Receiving response...";
                }), cancellation.Token);

            if (firstAnswer is not null)
            {
                firstAnswer.Message = new ChatMessage("assistant", response.Content);
                firstAnswer.IncludeInHistory = true;
            }
            else
            {
                Messages.Add(new ChatEntry("System", "The model returned no response text.", includeInHistory: false));
            }
            activity.Content = "Response complete.";
            LastElapsed = $"Last: {stopwatch.Elapsed.TotalSeconds:F2}s";
            TokenRate = response.TokensPerSecond is double rate
                ? $"Speed: {(response.IsTokenRateEstimated ? "~" : "")}{rate:F1} tk/s"
                : "Speed: -- tk/s";
            UpdateStatusForSelection();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            activity.Content = "Request stopped.";
            LastElapsed = $"Last: {stopwatch.Elapsed.TotalSeconds:F2}s";
        }
        catch (Exception ex)
        {
            activity.Content = $"Request failed: {ex.Message}";
            Status = "Offline";
            StatusColor = "#D92D20";
            LastElapsed = $"Last: {stopwatch.Elapsed.TotalSeconds:F2}s";
        }
        finally
        {
            _sendCancellation = null;
            IsSending = false;
        }
    }

    public void StopSending() => _sendCancellation?.Cancel();

    public void ResolveApproval(bool approved) => _approval?.TrySetResult(approved);

    private async Task<bool> RequestApprovalAsync(ToolApproval preview, string model, bool recording, CancellationToken cancellationToken)
    {
        var decision = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ApprovalText = $"Tool: {preview.ToolName}\n{preview.Target}" +
                (preview.Diff is null ? "" : $"\n{preview.Diff}") +
                $"\nOutput will be sent to the selected {(model.StartsWith("cloud:", StringComparison.OrdinalIgnoreCase) ? "cloud" : "local")} model. " +
                "Redaction is best-effort; do not approve actions that expose secrets." +
                (recording ? $"\nIf approved, this action will be saved to {_settingsStore.DatasetPath}. Redaction may miss sensitive information." : "");
            _approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            OnPropertyChanged(nameof(IsApprovalVisible));
            return _approval;
        });
        using var registration = cancellationToken.Register(() => decision.TrySetCanceled(cancellationToken));
        try
        {
            return await decision.Task.ConfigureAwait(false);
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_approval == decision)
                {
                    _approval = null;
                    ApprovalText = string.Empty;
                    OnPropertyChanged(nameof(IsApprovalVisible));
                }
            });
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
