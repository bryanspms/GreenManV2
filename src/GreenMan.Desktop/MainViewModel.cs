using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Threading;
using GreenMan.Core.AI;
using GreenMan.Core.Audio;
using GreenMan.Core.Documents;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using GreenMan.Platform.Linux;
using GreenMan.Platform.Windows;

namespace GreenMan.Desktop;

public sealed class ChatEntry : INotifyPropertyChanged
{
    private string _content;
    private bool _isSpeaking;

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
    public bool CanSpeak => Role == "Assistant";
    public bool IsSpeaking
    {
        get => _isSpeaking;
        set
        {
            if (_isSpeaking == value) return;
            _isSpeaking = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSpeaking)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SpeakLabel)));
        }
    }
    public string SpeakLabel => IsSpeaking ? "Stop speaking" : "Speak";
}

public sealed class UiSettings
{
    public string CloudApiBase { get; set; } = "https://api.openai.com";
    public string PermissionProfile { get; set; } = "Strict";
    public string ThemeVariant { get; set; } = "Light";
    public string? WorkspacePath { get; set; }
    public bool AutoSpeak { get; set; }
    public string PiperModelPath { get; set; } = "";
    public string WhisperModelPath { get; set; } = "";
    public string WhisperExecutable { get; set; } = "whisper-cli";
    public string? SelectedGpuId { get; set; }
}

public sealed record PiperVoice(string Label, string Path)
{
    public override string ToString() => Label;
}

public sealed record GpuChoice(string? Id, string Name, bool IsUnavailable = false)
{
    public override string ToString() => Name;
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
    private readonly ITextToSpeechService _speech;
    private readonly IAudioRecorder _audioRecorder;
    private readonly ISpeechToTextService? _speechToText;
    private readonly SemaphoreSlim _speechGate = new(1, 1);
    private readonly CancellationTokenSource _audioLifetime = new();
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
    private string _gpuTooltip = "GPU telemetry unavailable.";
    private string _gpuSelectionStatus = "";
    private GpuChoice? _selectedGpu;
    private bool _refreshingGpuChoices;
    private int _gpuSelectionVersion;
    private int _gpuListVersion;
    private bool _telemetryRefreshing;
    private bool _telemetryRefreshPending;
    private OpenAICompatibleProvider? _cloudProvider;
    private bool _autoSpeak;
    private string _piperModelPath = "";
    private PiperVoice? _selectedPiperVoice;
    private string _piperVoiceStatus = "";
    private bool _refreshingPiperVoices;
    private string _whisperModelPath = "";
    private string _whisperExecutable = "whisper-cli";
    private bool _isRecording;
    private bool _isTranscribing;
    private CancellationTokenSource? _recordingStop;
    private CancellationTokenSource? _transcriptionCancel;
    private CancellationTokenSource? _speechCancellation;
    private ChatEntry? _speakingEntry;
    private AvatarLipSyncFrame _lipSyncFrame;
    private string _avatarLipSyncStatus = "";

    public MainViewModel(UiSettingsStore? settingsStore = null, bool startBackground = true, ProviderRouter? router = null,
        IScreenCapture? screenCapture = null, ITextToSpeechService? speech = null, IAudioRecorder? audioRecorder = null,
        ISpeechToTextService? speechToText = null, ISecretStore? secretStore = null, ISystemTelemetry? telemetry = null)
    {
        _router = router ?? new ProviderRouter();
        _settingsStore = settingsStore ?? new UiSettingsStore();
        _settings = _settingsStore.Load();
        _cloudApiBase = _settings.CloudApiBase;
        _permissionProfile = _settings.PermissionProfile;
        _autoSpeak = _settings.AutoSpeak;
        _piperModelPath = _settings.PiperModelPath ?? "";
        _whisperModelPath = _settings.WhisperModelPath ?? "";
        _whisperExecutable = _settings.WhisperExecutable ?? "whisper-cli";

        _secretStore = secretStore ?? (OperatingSystem.IsLinux()
            ? new LinuxSecretStore()
            : OperatingSystem.IsWindows()
                ? new WindowsSecretStore()
                : throw new PlatformNotSupportedException("GreenMan supports Linux and Windows."));

        _telemetry = telemetry ?? (OperatingSystem.IsLinux()
            ? new LinuxSystemTelemetry()
            : OperatingSystem.IsWindows()
                ? new WindowsSystemTelemetry()
                : throw new PlatformNotSupportedException("System telemetry supports Linux and Windows."));
        _telemetry.SelectedGpuId = _settings.SelectedGpuId;
        _screenCapture = screenCapture ?? (OperatingSystem.IsLinux()
            ? new PortalScreenCapture()
            : new WindowsScreenCapture());
        _speech = speech ?? (OperatingSystem.IsLinux()
            ? new LinuxTextToSpeechService(() => PiperModelPath)
            : new WindowsTextToSpeechService());
        _audioRecorder = audioRecorder ?? (OperatingSystem.IsLinux() ? new LinuxAudioRecorder() : new WindowsAudioRecorder());
        _speechToText = speechToText;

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
            _ = RefreshGpuChoicesAsync();
            _ = RefreshTelemetryAsync();
            _telemetryTimer.Start();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<string> Models { get; }
    public ObservableCollection<ChatEntry> Messages { get; }
    public ObservableCollection<DocumentReadResult> Attachments { get; } = [];
    public ObservableCollection<PiperVoice> PiperVoices { get; } = [];
    public ObservableCollection<GpuChoice> GpuChoices { get; } = [];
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
            {
                OnPropertyChanged(nameof(CanSend));
                OnPropertyChanged(nameof(CanUseMicrophone));
                OnPropertyChanged(nameof(AvatarActivity));
            }
        }
    }

    public bool CanSend => !IsSending && !IsRecording && !IsTranscribing;

    public bool AutoSpeak { get => _autoSpeak; set => SetField(ref _autoSpeak, value); }
    public string PiperModelPath
    {
        get => _piperModelPath;
        set
        {
            if (SetField(ref _piperModelPath, value))
            {
                _selectedPiperVoice = PiperVoices.FirstOrDefault(voice => voice.Path == value);
                OnPropertyChanged(nameof(SelectedPiperVoice));
            }
        }
    }
    public PiperVoice? SelectedPiperVoice
    {
        get => _selectedPiperVoice;
        set
        {
            if (!_refreshingPiperVoices && value is not null && SetField(ref _selectedPiperVoice, value))
                PiperModelPath = value.Path;
        }
    }
    public string PiperVoiceStatus { get => _piperVoiceStatus; private set => SetField(ref _piperVoiceStatus, value); }

    public void RefreshPiperVoices()
    {
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var errors = new List<string>();
        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "piper", "voices");
        var directories = new List<(string Path, bool Recursive)> { (Environment.CurrentDirectory, false), (dataDirectory, true) };
        try
        {
            if (!string.IsNullOrWhiteSpace(PiperModelPath))
            {
                var configuredDirectory = Path.GetDirectoryName(Path.GetFullPath(PiperModelPath));
                if (configuredDirectory is not null) directories.Add((configuredDirectory, false));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"Invalid configured model path: {ex.Message}");
        }

        foreach (var (directory, recursive) in directories.Distinct())
        {
            try
            {
                if (!Directory.Exists(directory)) continue;
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = recursive,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false
                };
                foreach (var path in Directory.EnumerateFiles(directory, "*.onnx", options))
                    if (File.Exists(path + ".json")) paths.Add(Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Could not scan {directory}: {ex.Message}");
            }
        }

        var current = PiperModelPath;
        _refreshingPiperVoices = true;
        try
        {
            PiperVoices.Clear();
            PiperVoices.Add(new PiperVoice("System default (espeak-ng)", ""));
            foreach (var path in paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                PiperVoices.Add(new PiperVoice($"{Path.GetFileNameWithoutExtension(path)} - {Path.GetDirectoryName(path)}", path));
            if (current.Length > 0 && !PiperVoices.Any(voice => voice.Path == current))
                PiperVoices.Add(new PiperVoice($"Configured: {current}", current));
            _selectedPiperVoice = PiperVoices.First(voice => voice.Path == current);
        }
        finally { _refreshingPiperVoices = false; }
        OnPropertyChanged(nameof(SelectedPiperVoice));
        PiperVoiceStatus = errors.Count > 0 ? string.Join(" ", errors) :
            paths.Count == 0 ? "No local Piper voices found. Browse to an installed .onnx voice." :
            $"{paths.Count} local Piper voice(s) found.";
    }

    public void ReportPiperVoiceError(string message) => PiperVoiceStatus = message;

    public string WhisperModelPath { get => _whisperModelPath; set => SetField(ref _whisperModelPath, value); }
    public string WhisperExecutable { get => _whisperExecutable; set => SetField(ref _whisperExecutable, value); }
    public bool IsRecording
    {
        get => _isRecording;
        private set { if (SetField(ref _isRecording, value)) { OnPropertyChanged(nameof(MicrophoneLabel)); OnPropertyChanged(nameof(CanSend)); OnPropertyChanged(nameof(AvatarActivity)); } }
    }
    public bool IsTranscribing
    {
        get => _isTranscribing;
        private set { if (SetField(ref _isTranscribing, value)) { OnPropertyChanged(nameof(MicrophoneLabel)); OnPropertyChanged(nameof(CanSend)); OnPropertyChanged(nameof(AvatarActivity)); } }
    }
    public AvatarState AvatarActivity => IsRecording ? AvatarState.Listening :
        _speakingEntry is not null ? AvatarState.Speaking :
        IsSending || IsTranscribing ? AvatarState.Thinking : AvatarState.Idle;
    public AvatarLipSyncFrame LipSyncFrame { get => _lipSyncFrame; private set => SetField(ref _lipSyncFrame, value); }
    public string AvatarLipSyncStatus
    {
        get => _avatarLipSyncStatus;
        private set
        {
            if (SetField(ref _avatarLipSyncStatus, value))
                OnPropertyChanged(nameof(HasAvatarLipSyncStatus));
        }
    }
    public bool HasAvatarLipSyncStatus => !string.IsNullOrEmpty(AvatarLipSyncStatus);
    public string MicrophoneLabel => IsRecording ? "Stop mic" : IsTranscribing ? "Cancel transcription" : "Mic";
    public bool CanUseMicrophone => !IsSending;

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

    public string GpuTooltip { get => _gpuTooltip; private set => SetField(ref _gpuTooltip, value); }
    public string GpuSelectionStatus { get => _gpuSelectionStatus; private set => SetField(ref _gpuSelectionStatus, value); }
    public GpuChoice? SelectedGpu
    {
        get => _selectedGpu;
        set
        {
            if (_refreshingGpuChoices || value is null || !SetField(ref _selectedGpu, value)) return;
            _telemetry.SelectedGpuId = value.Id;
            _gpuSelectionVersion++;
            GpuSelectionStatus = value.IsUnavailable
                ? "The selected GPU is unavailable; no other GPU will be substituted."
                : GpuChoices.Any(choice => choice.Id is not null && !choice.IsUnavailable) ? "" : "No supported GPUs detected.";
            GpuText = "GPU: --";
            GpuTemperature = "--";
            GpuTooltip = "Updating GPU telemetry...";
            _ = RefreshTelemetryAsync();
        }
    }

    public async Task RefreshGpuChoicesAsync()
    {
        var version = ++_gpuListVersion;
        try
        {
            var devices = await _telemetry.ListGpusAsync();
            if (version != _gpuListVersion) return;
            var selectedId = _telemetry.SelectedGpuId;
            _refreshingGpuChoices = true;
            try
            {
                GpuChoices.Clear();
                GpuChoices.Add(new GpuChoice(null, "Automatic"));
                foreach (var device in devices)
                    GpuChoices.Add(new GpuChoice(device.Id, device.Name));
                if (selectedId is not null && !GpuChoices.Any(choice => choice.Id == selectedId))
                    GpuChoices.Add(new GpuChoice(selectedId, $"Unavailable: {selectedId}", IsUnavailable: true));
                _selectedGpu = GpuChoices.First(choice => choice.Id == selectedId);
            }
            finally { _refreshingGpuChoices = false; }
            OnPropertyChanged(nameof(SelectedGpu));
            GpuSelectionStatus = selectedId is not null && devices.All(device => device.Id != selectedId)
                ? "The selected GPU is unavailable; no other GPU will be substituted."
                : devices.Count == 0 ? "No supported GPUs detected." : "";
            _gpuSelectionVersion++;
            await RefreshTelemetryAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            if (version == _gpuListVersion) GpuSelectionStatus = $"Could not list GPUs: {ex.Message}";
        }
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
        if (!CanSend) return;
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
                var assistantInstructions = _settings.WorkspacePath is null
                    ? "No workspace is selected. File tools require absolute paths and approval outside a workspace. "
                    : "A workspace is selected. Relative file paths are resolved within it; use '.' to list its root. ";
                assistantInstructions += "Use tool results to determine whether actions succeeded, and request approval where required. " +
                    "Each shell tool call runs in a fresh process, so activation and directory changes do not persist between calls.";
                if (OperatingSystem.IsLinux())
                    assistantInstructions += " For Python project dependencies, prefer a project-local virtual environment; " +
                        "use its Python executable with -m pip rather than sudo pip or sudo python -m pip. " +
                        "Do not bypass externally managed Python restrictions. If venv support is missing, " +
                        "explain how to install the appropriate OS package and obtain approval before system changes.";
                history.Insert(0, new ChatMessage("system", assistantInstructions));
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
                {
                    assistantFirstAnswer = new ChatEntry("Assistant", answer);
                    Messages.Add(assistantFirstAnswer);
                }
                activity.Content = "Response complete.";
                LastElapsed = $"Last: {stopwatch.Elapsed.TotalSeconds:F2}s";
                TokenRate = finalCompletion?.TokensPerSecond is double assistantRate
                    ? $"Speed: {(finalCompletion.IsTokenRateEstimated ? "~" : "")}{assistantRate:F1} tk/s"
                    : "Speed: -- tk/s";
                UpdateStatusForSelection();
                if (AutoSpeak) _ = SpeakEntryAsync(assistantFirstAnswer);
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
            if (AutoSpeak && firstAnswer is not null) _ = SpeakEntryAsync(firstAnswer);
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

    public async Task ToggleSpeechAsync(ChatEntry entry)
    {
        if (!entry.CanSpeak) return;
        if (IsRecording)
        {
            Messages.Add(new ChatEntry("System", "Stop the microphone before playing speech.", includeInHistory: false));
            return;
        }
        if (ReferenceEquals(_speakingEntry, entry))
        {
            _speechCancellation?.Cancel();
            return;
        }
        await SpeakEntryAsync(entry);
    }

    private async Task SpeakEntryAsync(ChatEntry entry)
    {
        var text = entry.Message?.Content ?? entry.Content;
        if (string.IsNullOrWhiteSpace(text)) return;
        _speechCancellation?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_audioLifetime.Token);
        _speechCancellation = cancellation;
        _speakingEntry = entry;
        LipSyncFrame = default;
        AvatarLipSyncStatus = "Lip sync unavailable for this voice.";
        OnPropertyChanged(nameof(AvatarActivity));
        entry.IsSpeaking = true;
        var acquired = false;
        ISpeechAnimationSource? animation = null;
        Action<AvatarLipSyncFrame>? frameHandler = null;
        Action<bool>? availabilityHandler = null;
        try
        {
            await _speechGate.WaitAsync(cancellation.Token);
            acquired = true;
            if (_speech is ISpeechAnimationSource source)
            {
                animation = source;
                frameHandler = frame => Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_speechCancellation, cancellation) && !cancellation.IsCancellationRequested)
                        LipSyncFrame = frame;
                });
                availabilityHandler = available => Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_speechCancellation, cancellation) && !cancellation.IsCancellationRequested)
                        AvatarLipSyncStatus = available ? "Lip sync active (approximate)." : "Lip sync unavailable for this voice.";
                });
                animation.LipSyncFrame += frameHandler;
                animation.LipSyncAvailable += availabilityHandler;
            }
            await _speech.SpeakAsync(text, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or
                                   System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or
                                   NotSupportedException or ArgumentException or OperationCanceledException)
        {
            Messages.Add(new ChatEntry("System", $"Speech playback failed: {ex.Message}", includeInHistory: false));
        }
        finally
        {
            if (animation is not null)
            {
                animation.LipSyncFrame -= frameHandler;
                animation.LipSyncAvailable -= availabilityHandler;
            }
            if (acquired) _speechGate.Release();
            entry.IsSpeaking = false;
            if (ReferenceEquals(_speechCancellation, cancellation))
            {
                _speechCancellation = null;
                _speakingEntry = null;
                LipSyncFrame = default;
                AvatarLipSyncStatus = "";
                OnPropertyChanged(nameof(AvatarActivity));
            }
        }
    }

    public async Task ToggleMicrophoneAsync()
    {
        if (IsRecording) { _recordingStop?.Cancel(); return; }
        if (IsTranscribing) { _transcriptionCancel?.Cancel(); return; }
        if (!CanUseMicrophone) return;
        try
        {
            ISpeechToTextService transcription;
            if (_speechToText is not null) transcription = _speechToText;
            else
            {
                var whisper = new WhisperSpeechToTextService(WhisperModelPath.Trim(), WhisperExecutable.Trim());
                whisper.EnsureAvailable();
                transcription = whisper;
            }
            using var temp = new TemporaryAudioDirectory();
            using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var transcriptionCancellation = CancellationTokenSource.CreateLinkedTokenSource(_audioLifetime.Token);
            _recordingStop = recording;
            _transcriptionCancel = transcriptionCancellation;
            IsRecording = true;
            _speechCancellation?.Cancel();
            await _speechGate.WaitAsync(recording.Token);
            _speechGate.Release();
            if (_audioLifetime.IsCancellationRequested) return;
            await _audioRecorder.RecordAsync(temp.File("recording.wav"), recording.Token);
            IsRecording = false;
            if (_audioLifetime.IsCancellationRequested) return;
            IsTranscribing = true;
            var text = await transcription.TranscribeAsync(temp.File("recording.wav"), transcriptionCancellation.Token);
            transcriptionCancellation.Token.ThrowIfCancellationRequested();
            Prompt = string.IsNullOrWhiteSpace(Prompt) ? text : Prompt.TrimEnd() + " " + text;
        }
        catch (OperationCanceledException) when (_audioLifetime.IsCancellationRequested || _transcriptionCancel?.IsCancellationRequested == true)
        {
            if (!_audioLifetime.IsCancellationRequested)
                Messages.Add(new ChatEntry("System", "Transcription cancelled.", includeInHistory: false));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or
                                   System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or
                                   NotSupportedException or ArgumentException or OperationCanceledException)
        {
            Messages.Add(new ChatEntry("System", $"Microphone input failed: {ex.Message}", includeInHistory: false));
        }
        finally
        {
            _recordingStop = null;
            _transcriptionCancel = null;
            IsRecording = false;
            IsTranscribing = false;
        }
    }

    public void StopAudio()
    {
        _audioLifetime.Cancel();
        _recordingStop?.Cancel();
        _speechCancellation?.Cancel();
    }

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
        _settings.AutoSpeak = AutoSpeak;
        _settings.PiperModelPath = PiperModelPath.Trim();
        _settings.WhisperModelPath = WhisperModelPath.Trim();
        _settings.WhisperExecutable = WhisperExecutable.Trim();
        _settings.SelectedGpuId = _telemetry.SelectedGpuId;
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
        if (_telemetryRefreshing)
        {
            _telemetryRefreshPending = true;
            return;
        }
        _telemetryRefreshing = true;
        try
        {
            do
            {
                _telemetryRefreshPending = false;
                await RefreshTelemetryOnceAsync();
            } while (_telemetryRefreshPending);
        }
        finally { _telemetryRefreshing = false; }
    }

    private async Task RefreshTelemetryOnceAsync()
    {
        var version = _gpuSelectionVersion;
        try
        {
            var snapshot = await _telemetry.GetSnapshotAsync();
            if (version != _gpuSelectionVersion) return;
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
            GpuTooltip = snapshot.ActiveGpuName is null ? "Selected GPU is unavailable." :
                snapshot.GpuUsagePercent is null && snapshot.GpuTemperatureC is null
                    ? $"Monitoring: {snapshot.ActiveGpuName} (metrics unavailable)"
                    : $"Monitoring: {snapshot.ActiveGpuName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            if (version != _gpuSelectionVersion) return;
            CpuText = "CPU: --";
            CpuTemperature = "--";
            GpuText = "GPU: --";
            GpuTemperature = "--";
            GpuTooltip = $"Telemetry unavailable: {ex.Message}";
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
