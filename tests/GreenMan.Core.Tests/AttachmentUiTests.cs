using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.SpellChecker;
using Avalonia.Styling;
using Avalonia.VisualTree;
using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Desktop;
using GreenMan.Desktop.Controls;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class AttachmentUiTests
{
    private sealed class WaitingProvider(string outcome = "response") : ILlmProvider
    {
        public ProviderKind Kind => ProviderKind.Local;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseOutput { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource OutputSent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseCompletion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["test"]);
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async Task<ChatResponseMetrics> CompleteStreamingAsync(
            LlmRequest request, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken = default)
        {
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, string.Empty));
            Started.TrySetResult();
            await ReleaseOutput.Task.WaitAsync(cancellationToken);
            if (outcome == "error") throw new HttpRequestException("Test failure");
            if (outcome == "response")
            {
                await onUpdate(new ChatStreamUpdate(ChatStreamKind.Thinking, "Thinking"));
                OutputSent.TrySetResult();
                await ReleaseCompletion.Task.WaitAsync(cancellationToken);
                await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, "Done"));
            }
            return new ChatResponseMetrics(TimeSpan.Zero, TimeSpan.Zero, 0, 0, Kind, "test",
                outcome == "response" ? "Done" : string.Empty);
        }
    }

    private sealed class ToolOnlyWaitingProvider : ILlmProvider
    {
        private int _calls;
        public ProviderKind Kind => ProviderKind.Local;
        public TaskCompletionSource NextTurnStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["test"]);
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async Task<ToolCallCompletion> CompleteWithToolsAsync(
            LlmRequest request, IReadOnlyList<ToolSpec>? tools = null, CancellationToken cancellationToken = default)
        {
            if (_calls++ == 0)
                return new ToolCallCompletion(null, [new ToolCall("1", "unknown_tool", "{}")], "test", TimeSpan.Zero);
            NextTurnStarted.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            return new ToolCallCompletion("Done", [], "test", TimeSpan.Zero);
        }
    }

    private sealed class StreamingProvider : ILlmProvider
    {
        public ProviderKind Kind => ProviderKind.Local;
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<LlmRequest> Requests { get; } = [];
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["test"]);
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async Task<ChatResponseMetrics> CompleteStreamingAsync(
            LlmRequest request, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Thinking, "Checking"));
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, "Hello"));
            Started.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, " world"));
            return new ChatResponseMetrics(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1),
                3, 10, Kind, "test", "Hello world", 5);
        }
    }

    private sealed class ToolProvider(string toolName = "run_shell_command", string arguments = """{"command":"echo greenman"}""") : ILlmProvider
    {
        public ProviderKind Kind => ProviderKind.Local;
        public List<LlmRequest> Requests { get; } = [];
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["test"]);
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ToolCallCompletion> CompleteWithToolsAsync(
            LlmRequest request, IReadOnlyList<ToolSpec>? tools = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(request with { Messages = request.Messages.ToArray() });
            return Task.FromResult(Requests.Count == 1
                ? new ToolCallCompletion(null, [new ToolCall("1", toolName, arguments)], "test", TimeSpan.Zero)
                : new ToolCallCompletion("finished", [], "test", TimeSpan.Zero));
        }
    }

    private sealed class StreamingToolProvider : ILlmProvider
    {
        public ProviderKind Kind => ProviderKind.Local;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["test"]);
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async Task<ToolCallCompletion> CompleteWithToolsStreamingAsync(LlmRequest request,
            IReadOnlyList<ToolSpec> tools, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken = default)
        {
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Thinking, "Considering"));
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, "Part"));
            Started.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, "ial"));
            return new ToolCallCompletion("Partial", [], "test", TimeSpan.FromSeconds(1), "Considering", 5);
        }
    }

    private sealed class FakeScreenCapture : IScreenCapture
    {
        public int Calls { get; private set; }
        public Task<ChatImage> CaptureAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(new ChatImage("image/png", "AQID"));
        }
    }

    private sealed class FakeSpeech : ITextToSpeechService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Spoken { get; private set; }
        public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
        {
            Spoken = text;
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class FakeRateSpeech : ITextToSpeechService, ISpeechRateControl
    {
        public double Speed { get; set; }
        public Task SpeakAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeAnimatedSpeech : ITextToSpeechService, ISpeechAnimationSource, ISpeechWordTimingSource
    {
        public event Action<AvatarLipSyncFrame>? LipSyncFrame;
        public event Action<bool>? LipSyncAvailable;
        public event Action<SpeechWordProgress>? WordSpoken;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Spoken { get; private set; }
        public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
        {
            Spoken = text;
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        public void Publish(AvatarLipSyncFrame frame, bool available)
        {
            LipSyncAvailable?.Invoke(available);
            LipSyncFrame?.Invoke(frame);
        }
        public void PublishWord(SpeechWordProgress word) => WordSpoken?.Invoke(word);
    }

    private sealed class FakeRecorder : IAudioRecorder
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Path { get; private set; }
        public string? SelectedDeviceId { get; set; }
        public List<MediaDeviceInfo> Devices { get; } = [new("usb-mic", "USB Mic")];
        public Task<IReadOnlyList<MediaDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MediaDeviceInfo>>(Devices.ToArray());
        /// <summary>Audio delivered to the next recording only.</summary>
        public byte[]? Audio { get; set; }
        public async Task RecordAsync(string outputPath, CancellationToken stopToken, Action<ReadOnlyMemory<byte>>? onAudio = null)
        {
            Path = outputPath;
            Started.TrySetResult();
            if (Audio is { } audio)
            {
                Audio = null;
                onAudio?.Invoke(audio);
            }
            try { await Task.Delay(Timeout.InfiniteTimeSpan, stopToken); }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested) { }
            await File.WriteAllBytesAsync(outputPath, [1, 2]);
        }
    }

    private sealed class FakeTranscriber(bool waitForCancellation = false) : ISpeechToTextService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<string> TranscribeAsync(string audioFilePath, CancellationToken cancellationToken = default)
        {
            Assert.True(File.Exists(audioFilePath));
            Started.TrySetResult();
            if (waitForCancellation) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return "recognized speech";
        }
    }

    private sealed class FakeCameras : ICameraCatalog
    {
        public Task<IReadOnlyList<MediaDeviceInfo>> ListCamerasAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MediaDeviceInfo>>([new("cam-1", "Webcam")]);
    }

    private sealed class FakeCameraSession : GreenMan.Core.Video.CameraSession
    {
        public bool Released { get; private set; }
        public FakeCameraSession() => Publish([0xFF, 0xD8, 0xFF, 0xD9]);
        public void Unplug() => Fail("unplugged");
        protected override void Release() => Released = true;
    }

    private sealed class FakeCamera : ICameraCapture
    {
        public List<FakeCameraSession> Sessions { get; } = [];
        public string? Error { get; set; }
        public Task<ICameraSession> StartAsync(string? deviceId, CancellationToken cancellationToken = default)
        {
            if (Error is not null) return Task.FromException<ICameraSession>(new IOException(Error));
            Sessions.Add(new FakeCameraSession());
            return Task.FromResult<ICameraSession>(Sessions[^1]);
        }
    }

    [Fact]
    public async Task VideoStateDrivesCameraHandsFreeVoiceAndSnapshots()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-video-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                async Task WaitFor(Func<bool> condition)
                {
                    for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
                    Assert.True(condition());
                }

                var provider = new StreamingProvider();
                provider.Continue.SetResult();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var camera = new FakeCamera();
                var recorder = new FakeRecorder();
                var speech = new byte[32000 * 3]; // One second of sound, then two of silence.
                for (var i = 0; i < 32000; i += 2) speech[i + 1] = (byte)(i % 4 == 0 ? 0x20 : 0xE0);
                recorder.Audio = speech;
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router: router,
                    audioRecorder: recorder, speechToText: new FakeTranscriber(), secretStore: new FakeSecretStore(),
                    speech: new FakeSpeech(), cameraCapture: camera)
                { SelectedModel = "local:test", AutoSpeak = false };
                var window = new MainWindow(vm);
                window.Show();
                CameraPreviewWindow? Preview() => (CameraPreviewWindow?)typeof(MainWindow)
                    .GetField("_cameraWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .GetValue(window);

                var video = window.FindControl<Button>("VideoButton")!;
                video.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(vm.IsVideoActive);
                Assert.Contains("recording", video.Classes);
                Assert.NotNull(Preview());

                // The spoken sentence is sent with a picture once the speaker pauses, then listening resumes.
                await WaitFor(() => provider.Requests.Count == 1 && vm.IsRecording);
                var spoken = provider.Requests[0].Messages[^1];
                Assert.Equal("recognized speech", spoken.Content);
                Assert.Equal("image/jpeg", Assert.Single(spoken.Images!).MediaType);
                Assert.True(vm.CanSend);

                // Typing still works while listening, and earlier pictures are not sent again.
                vm.Prompt = "typed";
                await vm.SendPromptAsync();
                Assert.Single(provider.Requests[1].Messages, message => message.Images is not null);

                Preview()!.Close();
                Assert.False(vm.IsVideoActive);
                Assert.True(camera.Sessions[0].Released);
                Assert.DoesNotContain("recording", video.Classes);
                await WaitFor(() => !vm.IsRecording);
                Assert.Equal("Mic", vm.MicrophoneLabel);

                vm.Prompt = "What am I holding?";
                await vm.SendPromptAsync();
                Assert.True(vm.IsVideoActive);
                Assert.NotNull(provider.Requests[^1].Messages[^1].Images);
                Assert.False(vm.IsRecording);

                camera.Sessions[1].Unplug();
                await WaitFor(() => !vm.IsVideoActive);
                Assert.Null(Preview());
                Assert.Contains(vm.Messages, message => message.Content.Contains("unplugged"));

                camera.Error = "The selected camera is unavailable.";
                var sent = provider.Requests.Count;
                vm.Prompt = "What do you see?";
                await vm.SendPromptAsync();
                Assert.Equal(sent, provider.Requests.Count);
                Assert.Equal("What do you see?", vm.Prompt);
                await WaitFor(() => !vm.IsVideoActive);
                Assert.True(vm.CanSend);
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task MicrophoneAndCameraSelectionsPersistAndMissingDevicesAreKept()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-devices-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var vm = new MainViewModel(store, startBackground: false, audioRecorder: new FakeRecorder(),
                    secretStore: new FakeSecretStore(), cameras: new FakeCameras());
                var window = new MainWindow(vm);
                window.Show();
                await vm.RefreshMediaDevicesAsync();
                var microphoneCombo = window.FindControl<ComboBox>("MicrophoneCombo")!;
                var cameraCombo = window.FindControl<ComboBox>("CameraCombo")!;
                microphoneCombo.SelectedItem = vm.Microphones.Choices.Single(choice => choice.Id == "usb-mic");
                cameraCombo.SelectedItem = vm.Cameras.Choices.Single(choice => choice.Id == "cam-1");
                Assert.True(await vm.SaveSettingsAsync());
                window.Close();

                var recorder = new FakeRecorder();
                recorder.Devices.Clear();
                var restored = new MainViewModel(store, startBackground: false, audioRecorder: recorder,
                    secretStore: new FakeSecretStore(), cameras: new FakeCameras());
                Assert.Equal("usb-mic", recorder.SelectedDeviceId);
                await restored.RefreshMediaDevicesAsync();
                Assert.True(restored.Microphones.Selected!.IsUnavailable);
                Assert.Contains("no other microphone", restored.Microphones.Status);
                Assert.Equal("cam-1", restored.Cameras.Selected!.Id);
                Assert.Equal("usb-mic", store.Load().SelectedMicrophoneId);

                restored.Microphones.Selected = restored.Microphones.Choices.Single(choice => choice.Id is null);
                Assert.Null(recorder.SelectedDeviceId);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class FakeSecretStore : ISecretStore
    {
        public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeTelemetry : ISystemTelemetry
    {
        public string? SelectedGpuId { get; set; }
        public Func<string?, Task<SystemMetricsSnapshot>>? Snapshot { get; set; }
        public List<GpuDeviceInfo> Devices { get; } =
        [
            new("pci:0000:01:00.0", "Intel GPU", "Intel"),
            new("pci:0000:09:00.0", "AMD GPU", "AMD")
        ];
        public Task<IReadOnlyList<GpuDeviceInfo>> ListGpusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GpuDeviceInfo>>(Devices.ToArray());
        public Task<SystemMetricsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (Snapshot is not null) return Snapshot(SelectedGpuId);
            var selected = Devices.FirstOrDefault(device => device.Id == SelectedGpuId);
            return Task.FromResult(new SystemMetricsSnapshot(12, null, selected is null ? null : 42, selected is null ? null : 55,
                selected?.Name, DateTimeOffset.UtcNow));
        }
    }

    [Fact]
    public async Task GpuPickerDiscardsTelemetryFromPreviousSelection()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-gpu-race-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var previous = new TaskCompletionSource<SystemMetricsSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                var telemetry = new FakeTelemetry
                {
                    Snapshot = id => id is null ? previous.Task : Task.FromResult(
                        new SystemMetricsSnapshot(12, null, 73, 52, "AMD GPU", DateTimeOffset.UtcNow))
                };
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false,
                    secretStore: new FakeSecretStore(), telemetry: telemetry);
                var refresh = vm.RefreshGpuChoicesAsync();
                vm.SelectedGpu = vm.GpuChoices.Single(choice => choice.Name == "AMD GPU");
                previous.SetResult(new SystemMetricsSnapshot(12, null, 4, 33, "Old GPU", DateTimeOffset.UtcNow));
                await refresh.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("GPU: 73%", vm.GpuText);
                Assert.Contains("AMD GPU", vm.GpuTooltip);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public sealed class TestApplication
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }

    [Fact]
    public async Task PersistentMemoryCommandsAreLocalAndSurviveRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-memory-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var provider = new StreamingProvider();
                provider.Continue.SetResult();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var first = new MainViewModel(store, startBackground: false, router: router) { SelectedModel = "local:test" };
                Assert.Equal("[]", (await File.ReadAllTextAsync(store.MemoryPath)).Trim());
                if (!OperatingSystem.IsWindows())
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.MemoryPath));
                first.AttachImage([1, 2, 3], "image/png");
                async Task Command(MainViewModel vm, string text)
                {
                    vm.Prompt = text;
                    await vm.SendPromptAsync();
                }
                await Command(first, "/memories");
                Assert.Contains("No memories", first.Messages.Last().Content);
                await Command(first, "/remember Favorite color is green");
                Assert.Contains("cloud providers", first.Messages.Last().Content);
                Assert.Contains("remain attached", first.Messages.Last().Content);
                Assert.Single(first.Attachments);
                await Command(first, "/remember Prefers green tea");
                var other = new MainViewModel(store, startBackground: false, router: router);
                await Command(other, "/remember Uses Linux");
                await Command(other, "/remember Green lamp");
                await Command(first, "/memories");
                Assert.Contains("1. Favorite color is green", first.Messages.Last().Content);
                Assert.Contains("2. Prefers green tea", first.Messages.Last().Content);
                Assert.Contains("3. Uses Linux", first.Messages.Last().Content);
                Assert.Contains("4. Green lamp", first.Messages.Last().Content);
                await Command(first, "/remember");
                Assert.Contains("Usage:", first.Messages.Last().Content);
                await Command(first, "/memories extra");
                Assert.Contains("Usage:", first.Messages.Last().Content);
                await Command(first, "/forget");
                Assert.Contains("Usage:", first.Messages.Last().Content);
                await Command(first, "/forget 9999");
                Assert.Contains("Removed 0", first.Messages.Last().Content);
                await Command(first, "/unknown");
                Assert.Contains("Unknown command", first.Messages.Last().Content);
                Assert.Empty(provider.Requests);
                Assert.False(File.Exists(store.HistoryPath));
                first.Prompt = "Tell me about my preferences";
                await first.SendPromptAsync();
                var local = Assert.Single(provider.Requests);
                Assert.Contains(local.Messages, message => message.Role == "system" && message.Content.Contains("Green lamp"));
                Assert.Contains(local.Messages, message => message.Role == "user" && message.Images is { Count: 1 });
                Assert.Empty(first.Attachments);
                Assert.DoesNotContain(local.Messages, message => message.Content.Contains("/remember"));

                var cloud = new StreamingProvider();
                cloud.Continue.SetResult();
                var cloudRouter = new ProviderRouter();
                cloudRouter.Register(ProviderKind.Cloud, cloud);
                var restored = new MainViewModel(store, startBackground: false, router: cloudRouter)
                {
                    SelectedModel = "cloud:test",
                    Prompt = "What do you know?"
                };
                await restored.SendPromptAsync();
                var request = Assert.Single(cloud.Requests);
                var memoryMessage = Assert.Single(request.Messages, message => message.Role == "system");
                Assert.Contains("Favorite color is green", memoryMessage.Content);
                Assert.Contains("Prefers green tea", memoryMessage.Content);
                Assert.Contains("Uses Linux", memoryMessage.Content);
                Assert.Equal(ProviderKind.Cloud, request.Kind);
                Assert.DoesNotContain(request.Messages, message => message.Content.Contains("/remember"));
                restored.ContextTextBudget = 1024;
                restored.Prompt = new string('x', 1000);
                await restored.SendPromptAsync();
                Assert.Contains("omitted", restored.ContextStatus);
                Assert.Contains(cloud.Requests[1].Messages, message => message.Role == "system" && message.Content.Contains("Green lamp"));

                await Command(restored, "/forget 2");
                Assert.Contains("Removed 1", restored.Messages.Last().Content);
                await Command(restored, "/forget GREEN");
                Assert.Contains("Removed 2", restored.Messages.Last().Content);
                await Command(restored, "/memories");
                Assert.DoesNotContain("green", restored.Messages.Last().Content, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("1. Uses Linux", restored.Messages.Last().Content);
                restored.Prompt = "What remains?";
                await restored.SendPromptAsync();
                var updated = Assert.Single(cloud.Requests[2].Messages, message => message.Role == "system").Content;
                Assert.Contains("Uses Linux", updated);
                Assert.DoesNotContain("green", updated, StringComparison.OrdinalIgnoreCase);
                restored.ClearConversationHistory();
                Assert.True(File.Exists(store.MemoryPath));
                var afterClear = new MainViewModel(store, startBackground: false, router: cloudRouter);
                await Command(afterClear, "/memories");
                Assert.Contains("Uses Linux", afterClear.Messages.Last().Content);
                Assert.Equal(3, cloud.Requests.Count);
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task SlashSuggestionsSupportKeyboardAndForgetSelection()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-slash-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var vm = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore());
                vm.Prompt = "/remember Likes coffee";
                await vm.SendPromptAsync();
                vm.Prompt = "/remember Likes tea";
                await vm.SendPromptAsync();
                var window = new MainWindow(vm);
                window.Show();
                var input = window.FindControl<TextBox>("PromptInput")!;
                var popup = window.FindControl<Popup>("SlashSuggestionPopup")!;
                var list = window.FindControl<ListBox>("SlashSuggestionList")!;
                async Task Flush() => await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                static string Text(object? item) => ((TextBlock)((ListBoxItem)item!).Content!).Text!;
                input.Focus();
                window.KeyTextInput("/");
                await Flush();
                Assert.True(popup.IsOpen);
                Assert.Equal(new[] { "/remember", "/memories", "/forget" }, list.Items.Select(Text));
                window.KeyTextInput("fo");
                await Flush();
                Assert.Equal("/forget", Text(Assert.Single(list.Items)));
                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Equal("/forget ", input.Text);
                Assert.True(popup.IsOpen);
                Assert.Equal(new[] { "1. Likes coffee", "2. Likes tea" }, list.Items.Select(Text));
                window.KeyTextInput("tea");
                await Flush();
                Assert.Equal("2. Likes tea", Text(Assert.Single(list.Items)));
                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Equal("/forget 2", input.Text);
                Assert.False(popup.IsOpen);
                Assert.Contains("Likes tea", await File.ReadAllTextAsync(store.MemoryPath));
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Contains("Removed 1", vm.Messages.Last().Content);
                Assert.DoesNotContain("Likes tea", await File.ReadAllTextAsync(store.MemoryPath));
                input.Text = "/memories";
                await Flush();
                Assert.True(popup.IsOpen);
                Assert.Equal(-1, list.SelectedIndex);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Contains("1. Likes coffee", vm.Messages.Last().Content);
                input.Text = "/forget missing";
                await Flush();
                var noMatch = Assert.IsType<ListBoxItem>(Assert.Single(list.Items));
                Assert.False(noMatch.IsEnabled);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Contains("Removed 0", vm.Messages.Last().Content);
                input.Text = "/";
                await Flush();
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.False(popup.IsOpen);
                input.Text = "";
                await Flush();
                window.KeyTextInput("/");
                await Flush();
                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Equal("/remember ", input.Text);
                Assert.False(popup.IsOpen);
                window.KeyTextInput("A new fact");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Contains("A new fact", await File.ReadAllTextAsync(store.MemoryPath));
                input.Text = "ordinary / text";
                input.CaretIndex = input.Text.Length;
                await Flush();
                Assert.False(popup.IsOpen);
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
                await Flush();
                Assert.Contains("\n", input.Text);
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ForgetSuggestionDoesNotDeleteWrongMemoryIfListChanges()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-slash-stale-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var vm = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore());
                foreach (var fact in new[] { "first", "second", "third" })
                {
                    vm.Prompt = "/remember " + fact;
                    await vm.SendPromptAsync();
                }
                var window = new MainWindow(vm);
                window.Show();
                var input = window.FindControl<TextBox>("PromptInput")!;
                var popup = window.FindControl<Popup>("SlashSuggestionPopup")!;
                var list = window.FindControl<ListBox>("SlashSuggestionList")!;
                async Task Flush() => await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                input.Focus();
                input.Text = "/forget ";
                await Flush();
                Assert.True(popup.IsOpen);
                var second = Assert.IsType<ListBoxItem>(list.Items[1]);
                list.UpdateLayout();
                var popupRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(second));
                var click = second.TranslatePoint(new Point(second.Bounds.Width / 2, second.Bounds.Height / 2), popupRoot);
                Assert.NotNull(click);
                popupRoot.MouseDown(click.Value, MouseButton.Left, RawInputModifiers.None);
                popupRoot.MouseUp(click.Value, MouseButton.Left, RawInputModifiers.None);
                await Flush();
                Assert.Equal("/forget 2", input.Text);
                var other = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore()) { Prompt = "/forget 1" };
                await other.SendPromptAsync();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                await Flush();
                Assert.Contains("changed", vm.Messages.Last().Content);
                Assert.Equal(new[] { "second", "third" },
                    System.Text.Json.JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(store.MemoryPath)));

                await File.WriteAllTextAsync(store.MemoryPath, "invalid json");
                input.Text = "/forget ";
                await Flush();
                Assert.True(popup.IsOpen);
                var error = Assert.IsType<ListBoxItem>(Assert.Single(list.Items));
                Assert.False(error.IsEnabled);
                Assert.Contains("Could not load memories", Assert.IsType<TextBlock>(error.Content).Text);
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PersistentMemoriesReachEveryAssistantToolTurn()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-memory-assistant-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var provider = new ToolProvider("unknown_tool");
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router: router)
                {
                    SelectedModel = "local:test",
                    SelectedMode = "Assistant",
                    Prompt = "/remember Prefers concise answers"
                };
                await vm.SendPromptAsync();
                Assert.Empty(provider.Requests);
                vm.Prompt = "Use a tool";
                await vm.SendPromptAsync();
                Assert.Equal(2, provider.Requests.Count);
                Assert.All(provider.Requests, request =>
                {
                    var system = Assert.Single(request.Messages, message => message.Role == "system");
                    Assert.Contains("Prefers concise answers", system.Content);
                    Assert.Contains("Use tool results", system.Content);
                    Assert.DoesNotContain(request.Messages, message => message.Content.Contains("/remember"));
                });
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task UnavailableMemoryIsReportedWithoutLosingDataOrSendingRequest()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-memory-error-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                await File.WriteAllTextAsync(store.MemoryPath, "invalid json");
                var provider = new StreamingProvider();
                provider.Continue.SetResult();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(store, startBackground: false, router: router)
                {
                    SelectedModel = "local:test",
                    Prompt = "normal prompt"
                };
                Assert.Contains(vm.Messages, message => message.Content.Contains("could not be loaded"));
                await vm.SendPromptAsync();
                Assert.Contains("request not sent", vm.Messages.Last().Content);
                Assert.Equal("normal prompt", vm.Prompt);
                Assert.Empty(provider.Requests);
                vm.Prompt = "/remember new fact";
                await vm.SendPromptAsync();
                Assert.Contains("operation failed", vm.Messages.Last().Content);
                Assert.Equal("invalid json", await File.ReadAllTextAsync(store.MemoryPath));

                await File.WriteAllTextAsync(store.MemoryPath, "[\"existing\"]");
                using (new FileStream(store.MemoryPath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    vm.Prompt = "/remember blocked";
                    await vm.SendPromptAsync();
                    Assert.Contains("operation failed", vm.Messages.Last().Content);
                    Assert.Equal("[\"existing\"]", await File.ReadAllTextAsync(store.MemoryPath));
                }
                vm.Prompt = "try again";
                await vm.SendPromptAsync();
                var request = Assert.Single(provider.Requests);
                Assert.Contains(request.Messages, message => message.Role == "system" && message.Content.Contains("existing"));
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ConversationPersistsTextAndReusesItWithCloudModels()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-history-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var provider = new StreamingProvider();
                provider.Continue.SetResult();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var first = new MainViewModel(store, startBackground: false, router: router)
                {
                    SelectedModel = "local:test",
                    Prompt = "Remember this"
                };
                var path = Path.Combine(directory, "document.txt");
                await File.WriteAllTextAsync(path, "document excerpt");
                await first.AttachFileAsync(path);
                first.AttachImage([1, 2, 3], "image/png");
                await first.SendPromptAsync();
                var saved = await File.ReadAllTextAsync(store.HistoryPath);
                Assert.Contains("document excerpt", saved);
                Assert.DoesNotContain("AQID", saved);
                Assert.Contains("Image attachment was not retained", saved);
                if (!OperatingSystem.IsWindows())
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.HistoryPath));

                var cloud = new StreamingProvider();
                cloud.Continue.SetResult();
                var cloudRouter = new ProviderRouter();
                cloudRouter.Register(ProviderKind.Cloud, cloud);
                var restored = new MainViewModel(store, startBackground: false, router: cloudRouter)
                {
                    SelectedModel = "cloud:test",
                    Prompt = "What did I say?"
                };
                Assert.Contains(restored.Messages, entry => entry.Role == "You" && entry.Content.Contains("document excerpt"));
                await restored.SendPromptAsync();
                var request = Assert.Single(cloud.Requests);
                Assert.Equal(ProviderKind.Cloud, request.Kind);
                Assert.Contains(request.Messages, message => message.Role == "user" &&
                    message.Content.Contains("Remember this") && message.Content.Contains("document excerpt") &&
                    message.Content.Contains("Image attachment was not retained") && message.Images is null);
                Assert.Contains(request.Messages, message => message.Role == "assistant" && message.Content == "Hello world");
                Assert.Equal("What did I say?", request.Messages[^1].Content);
                restored.ClearConversationHistory();
                Assert.False(File.Exists(store.HistoryPath));
                var cleared = new MainViewModel(store, startBackground: false, router: cloudRouter);
                Assert.DoesNotContain(cleared.Messages, entry => entry.Content.Contains("Remember this"));
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task ContextBudgetKeepsNewestWholeTurnsAndRejectsOversizeInput()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-context-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var provider = new StreamingProvider();
                provider.Continue.SetResult();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router: router)
                {
                    SelectedModel = "local:test",
                    ContextTextBudget = 1024,
                    Prompt = new string('a', 600)
                };
                await vm.SendPromptAsync();
                vm.Prompt = new string('b', 500);
                await vm.SendPromptAsync();
                var request = provider.Requests[1];
                Assert.Single(request.Messages);
                Assert.Equal(new string('b', 500), request.Messages[0].Content);
                Assert.Contains("omitted 2 older message(s)", vm.ContextStatus);
                Assert.Contains(new string('a', 600), await File.ReadAllTextAsync(new UiSettingsStore(directory).HistoryPath));

                vm.Prompt = string.Concat(Enumerable.Repeat("😀", 300));
                await vm.SendPromptAsync();
                Assert.Equal(2, provider.Requests.Count);
                Assert.NotEmpty(vm.Prompt);
                Assert.Contains("exceed", vm.ContextStatus);
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task CorruptHistoryIsPreservedUntilConfirmedClear()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-history-error-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                await File.WriteAllTextAsync(store.HistoryPath, "invalid history");
                var provider = new StreamingProvider();
                provider.Continue.SetResult();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(store, startBackground: false, router: router, secretStore: new FakeSecretStore())
                {
                    SelectedModel = "local:test",
                    Prompt = "still works"
                };
                Assert.Contains("could not be loaded", vm.HistoryStatus);
                await vm.SendPromptAsync();
                Assert.Equal("invalid history", await File.ReadAllTextAsync(store.HistoryPath));

                var window = new MainWindow(vm);
                window.Show();
                window.FindControl<Button>("SettingsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var budget = window.FindControl<NumericUpDown>("ContextBudgetInput")!;
                budget.Value = 2048;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal(2048, vm.ContextTextBudget);
                await vm.SaveSettingsAsync();
                Assert.Equal(2048, store.Load().ContextTextBudget);
                var confirmation = window.FindControl<StackPanel>("ClearHistoryConfirmation")!;
                window.FindControl<Button>("ClearHistoryButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(confirmation.IsVisible);
                window.FindControl<Button>("CancelClearHistoryButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(File.Exists(store.HistoryPath));
                window.FindControl<Button>("ClearHistoryButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                window.FindControl<Button>("ConfirmClearHistoryButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.False(File.Exists(store.HistoryPath));
                Assert.DoesNotContain(vm.Messages, message => message.Content == "still works");
                Assert.Contains("history cleared", vm.HistoryStatus);
                vm.Prompt = "new conversation";
                await vm.SendPromptAsync();
                Assert.Single(provider.Requests[^1].Messages);
                Assert.Contains("new conversation", await File.ReadAllTextAsync(store.HistoryPath));
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PromptSpellCheckOffersAmericanEnglishSuggestions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-spellcheck-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false);
                var window = new MainWindow(vm);
                window.Show();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var input = window.FindControl<TextBox>("PromptInput")!;
                var presenter = Assert.Single(input.GetVisualDescendants().OfType<SpellCheckerTextPresenter>());
                input.Text = "mispelled color";
                input.CaretIndex = 3;
                var errors = presenter.SpellChecker.CheckSpellingFullText(input.Text);
                Assert.Equal("mispelled", Assert.Single(errors).Word);
                Assert.Contains(presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns),
                    run => run.Properties?.TextDecorations?.Any(decoration => decoration.Location == TextDecorationLocation.Underline) == true);
                Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>()
                    .Where(box => box != input)
                    .SelectMany(box => box.GetVisualDescendants()), v => v is SpellCheckerTextPresenter);
                input.Focus();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var location = presenter.TextLayout.HitTestTextPosition(3);
                var point = presenter.TranslatePoint(new Point(location.X, location.Y + location.Height / 2), window);
                Assert.NotNull(point);
                window.MouseDown(point.Value, MouseButton.Right, RawInputModifiers.None);
                window.MouseUp(point.Value, MouseButton.Right, RawInputModifiers.None);
                var menu = Assert.IsType<MenuFlyout>(input.ContextFlyout);
                Assert.True(menu.IsOpen);
                var correction = menu.Items.OfType<MenuItem>().First(item => Equals(item.Header, "misspelled"));
                correction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal("misspelled color", input.Text);
                Assert.Equal(input.Text, vm.Prompt);
                menu.Hide();
                input.Text = "mispelled color";
                input.CaretIndex = "mispelled".Length;
                input.RaiseEvent(new ContextRequestedEventArgs());
                Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "misspelled"));
                menu.Hide();
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AssistantSpeechRemovesMarkupWithoutChangingDisplayedText()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-speech-text-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var speech = new FakeSpeech();
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, speech: speech);
                const string original = "## Heading\n- **Hello** _world_ 😊 [guide](https://example.com) `file_name`.";
                var entry = new ChatEntry("Assistant", original);
                var speaking = vm.ToggleSpeechAsync(entry);
                await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("Heading Hello world guide file_name.", speech.Spoken);
                Assert.Equal(original, entry.Content);
                var symbolsOnly = new ChatEntry("Assistant", "***😊***");
                await vm.ToggleSpeechAsync(symbolsOnly);
                await speaking;
                Assert.False(symbolsOnly.IsSpeaking);
                Assert.False(entry.IsSpeaking);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AvatarWindowIsIndependentResizableAndRequestsTopmost()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(() =>
            {
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, secretStore: new FakeSecretStore());
                var main = new MainWindow(vm);
                main.Show();
                var avatar = new AvatarWindow(new Border(), vm);
                avatar.Show();
                Assert.True(avatar.IsVisible);
                Assert.True(avatar.CanResize);
                Assert.True(avatar.Topmost);
                Assert.False(avatar.ShowActivated);
                avatar.Width = 560;
                avatar.Height = 600;
                Assert.Equal(560, avatar.Width);
                Assert.Equal(600, avatar.Height);
                avatar.Close();
                Assert.True(main.IsVisible);
                main.Close();
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AvatarPupilsIndicateWaitingForFirstModelOutput()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-waiting-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var provider = new WaitingProvider();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router, secretStore: new FakeSecretStore())
                { SelectedModel = "local:test", Prompt = "hi" };
                var main = new MainWindow(vm);
                main.Show();
                main.FindControl<Button>("AvatarButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var field = typeof(MainWindow).GetField("_avatarWindow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var avatar = Assert.IsType<AvatarWindow>(field.GetValue(main));
                var control = Assert.Single(avatar.GetVisualDescendants().OfType<HologramAvatarControl>());
                Assert.False(control.IsWaitingForModelOutput);

                var send = vm.SendPromptAsync();
                await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsWaitingForModelOutput);
                Assert.True(control.IsWaitingForModelOutput);
                avatar.Close();
                main.FindControl<Button>("AvatarButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                avatar = Assert.IsType<AvatarWindow>(field.GetValue(main));
                control = Assert.Single(avatar.GetVisualDescendants().OfType<HologramAvatarControl>());
                Assert.True(control.IsWaitingForModelOutput);
                provider.ReleaseOutput.SetResult();
                await provider.OutputSent.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsSending);
                Assert.False(vm.IsWaitingForModelOutput);
                Assert.False(control.IsWaitingForModelOutput);
                provider.ReleaseCompletion.SetResult();
                await send.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(vm.IsWaitingForModelOutput);
                main.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("error")]
    [InlineData("empty")]
    public async Task AvatarWaitingIndicatorClearsWithoutOutput(string outcome)
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-waiting-end-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var provider = new WaitingProvider(outcome);
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router, secretStore: new FakeSecretStore())
                { SelectedModel = "local:test", Prompt = "hi" };
                var send = vm.SendPromptAsync();
                await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsWaitingForModelOutput);
                if (outcome == "cancel") vm.StopSending();
                else provider.ReleaseOutput.SetResult();
                await send.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(vm.IsWaitingForModelOutput);
                Assert.False(vm.IsSending);
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AssistantToolOnlyOutputClearsWaitingIndicatorForLaterTurns()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-tool-output-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var provider = new ToolOnlyWaitingProvider();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router, secretStore: new FakeSecretStore())
                { SelectedModel = "local:test", SelectedMode = "Assistant", Prompt = "hi" };
                var send = vm.SendPromptAsync();
                await provider.NextTurnStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsSending);
                Assert.False(vm.IsWaitingForModelOutput);
                Assert.DoesNotContain(vm.Messages, m => m.Role == "Assistant" && string.IsNullOrEmpty(m.Content));
                provider.Continue.SetResult();
                await send.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(vm.IsWaitingForModelOutput);
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AvatarPondersUntilItStartsAnswering(bool autoSpeak)
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-ponder-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var provider = new StreamingProvider();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var speech = new FakeSpeech();
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router,
                    speech: speech, secretStore: new FakeSecretStore())
                { SelectedModel = "local:test", Prompt = "hi", AutoSpeak = autoSpeak };
                var main = new MainWindow(vm);
                main.Show();
                main.FindControl<Button>("AvatarButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var field = typeof(MainWindow).GetField("_avatarWindow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var control = Assert.Single(Assert.IsType<AvatarWindow>(field.GetValue(main))
                    .GetVisualDescendants().OfType<HologramAvatarControl>());

                var send = vm.SendPromptAsync();
                await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                // Answer text is streaming: only a spoken reply keeps the eyes raised.
                Assert.Equal(autoSpeak, control.IsPondering);
                provider.Continue.SetResult();
                await send.WaitAsync(TimeSpan.FromSeconds(5));
                if (autoSpeak) await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(control.IsPondering);
                vm.StopAudio();
                main.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AvatarIdleDelayPersistsAndBothWindowsWakeAvatar()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-idle-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var speech = new FakeSpeech();
                var vm = new MainViewModel(store, startBackground: false, speech: speech, secretStore: new FakeSecretStore());
                var main = new MainWindow(vm);
                main.Show();
                main.FindControl<NumericUpDown>("AvatarIdleDelayInput")!.Value = 1;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal(1, vm.AvatarIdleDelaySeconds);
                Assert.True(await vm.SaveSettingsAsync());
                Assert.Equal(1, store.Load().AvatarIdleDelaySeconds);
                var restored = new MainViewModel(store, startBackground: false, speech: new FakeSpeech(), secretStore: new FakeSecretStore());
                Assert.Equal(1, restored.AvatarIdleDelaySeconds);
                main.FindControl<Button>("AvatarButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var field = typeof(MainWindow).GetField("_avatarWindow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var avatar = Assert.IsType<AvatarWindow>(field.GetValue(main));
                var control = Assert.Single(avatar.GetVisualDescendants().OfType<HologramAvatarControl>());
                Assert.Equal(1, control.IdleDelaySeconds);
                var idleField = typeof(HologramAvatarControl).GetField("_idleAnimation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var animation = Assert.IsType<AvatarIdleAnimation>(idleField.GetValue(control));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                async Task WaitFor(Func<bool> condition)
                {
                    while (!condition()) await Task.Delay(25, timeout.Token);
                }

                await WaitFor(() => animation.Progress >= 0.15f);
                main.MouseMove(new Point(100, 100), RawInputModifiers.None);
                await WaitFor(() => animation.Progress <= 0.01f);
                await WaitFor(() => animation.Progress >= 0.15f);
                avatar.MouseMove(new Point(120, 120), RawInputModifiers.None);
                await WaitFor(() => animation.Progress <= 0.01f);
                await WaitFor(() => animation.Progress >= 0.15f);
                var entry = new ChatEntry("Assistant", "Hello");
                var speaking = vm.ToggleSpeechAsync(entry);
                await speech.Started.Task.WaitAsync(timeout.Token);
                await WaitFor(() => animation.Progress <= 0.01f);
                await vm.ToggleSpeechAsync(entry);
                await speaking;
                main.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AvatarVoiceSpeedSavesRestoresAndReportsSaveErrors()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-speed-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var speech = new FakeRateSpeech();
                var vm = new MainViewModel(store, startBackground: false, speech: speech, secretStore: new FakeSecretStore());
                var avatar = new AvatarWindow(new Border(), vm);
                avatar.Show();
                var slider = avatar.GetVisualDescendants().OfType<Slider>().Single();
                var speedPanel = avatar.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "VoiceSpeedPanel");
                Assert.False(speedPanel.IsVisible);
                avatar.MouseMove(new Point(120, 120), RawInputModifiers.None);
                Assert.True(speedPanel.IsVisible);
                avatar.UpdateLayout();
                var sliderPoint = slider.TranslatePoint(new Point(slider.Bounds.Width / 2, slider.Bounds.Height / 2), avatar);
                Assert.NotNull(sliderPoint);
                avatar.MouseMove(sliderPoint.Value, RawInputModifiers.None);
                Assert.True(speedPanel.IsVisible);
                avatar.MouseMove(new Point(-10, -10), RawInputModifiers.None);
                Assert.False(speedPanel.IsVisible);
                avatar.MouseMove(new Point(120, 120), RawInputModifiers.None);
                Assert.True(speedPanel.IsVisible);
                Assert.True(slider.IsEnabled);
                Assert.Equal(1, slider.Value);
                avatar.UpdateLayout();
                var clickPoint = slider.TranslatePoint(new Point(slider.Bounds.Width - 10, slider.Bounds.Height / 2), avatar);
                Assert.NotNull(clickPoint);
                avatar.MouseDown(clickPoint.Value, MouseButton.Left, RawInputModifiers.None);
                avatar.MouseUp(clickPoint.Value, MouseButton.Left, RawInputModifiers.None);
                Assert.True(speedPanel.IsVisible);
                Assert.True(slider.Value > 1);
                slider.Value = 1.5;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal(1.5, vm.VoiceSpeed, 6);
                Assert.Equal(1.5, speech.Speed, 6);
                Assert.Equal(1.5, store.Load().VoiceSpeed, 6);
                Assert.Contains("150", vm.VoiceSpeedLabel);
                var restoredSpeech = new FakeRateSpeech();
                var restored = new MainViewModel(store, startBackground: false, speech: restoredSpeech, secretStore: new FakeSecretStore());
                Assert.Equal(1.5, restored.VoiceSpeed, 6);
                Assert.Equal(1.5, restoredSpeech.Speed, 6);

                File.Delete(Path.Combine(directory, "settings.json"));
                Directory.CreateDirectory(Path.Combine(directory, "settings.json"));
                slider.Value = 1.7;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Contains("Could not save voice speed", vm.VoiceSpeedStatus);
                avatar.Close();

                var unsupported = new MainViewModel(store, startBackground: false, speech: new FakeSpeech(), secretStore: new FakeSecretStore());
                var unsupportedWindow = new AvatarWindow(new Border(), unsupported);
                unsupportedWindow.Show();
                Assert.False(unsupportedWindow.GetVisualDescendants().OfType<Slider>().Single().IsEnabled);
                Assert.Contains("unavailable", unsupported.VoiceSpeedStatus);
                unsupportedWindow.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AvatarButtonReopensOneWindowAndClosesItWithMainWindow()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-lifecycle-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(() =>
            {
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, secretStore: new FakeSecretStore());
                var main = new MainWindow(vm);
                main.Show();
                var button = main.FindControl<Button>("AvatarButton")!;
                var field = typeof(MainWindow).GetField("_avatarWindow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                void Click() => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

                Click();
                var first = Assert.IsType<AvatarWindow>(field.GetValue(main));
                Assert.True(first.IsVisible);
                Click();
                Assert.Same(first, field.GetValue(main));
                first.Close();
                Assert.True(main.IsVisible);
                Assert.Null(field.GetValue(main));
                Click();
                var reopened = Assert.IsType<AvatarWindow>(field.GetValue(main));
                Assert.NotSame(first, reopened);
                Assert.True(reopened.IsVisible);
                main.Close();
                Assert.False(reopened.IsVisible);
                Assert.Null(field.GetValue(main));
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AvatarReceivesSpeechFramesOnUiThreadAndDiscardsFramesAfterCancellation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-speech-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var speech = new FakeAnimatedSpeech();
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false,
                    speech: speech, secretStore: new FakeSecretStore());
                var avatar = new AvatarWindow(new Border(), vm);
                avatar.Show();
                var entry = vm.Messages[0];
                var speaking = vm.ToggleSpeechAsync(entry);
                await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Contains(avatar.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsVisible && text.Text == "Lip sync unavailable for this voice.");

                var frame = new AvatarLipSyncFrame(.8f, .2f, .7f);
                await Task.Run(() => speech.Publish(frame, true));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal(frame, vm.LipSyncFrame);
                Assert.Contains(avatar.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsVisible && text.Text == "Lip sync active (approximate).");

                speech.Publish(new AvatarLipSyncFrame(1, 1, 1), false);
                await vm.ToggleSpeechAsync(entry);
                await speaking.WaitAsync(TimeSpan.FromSeconds(5));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal(default, vm.LipSyncFrame);
                Assert.False(vm.HasAvatarLipSyncStatus);
                Assert.Equal(AvatarState.Idle, vm.AvatarActivity);
                avatar.Close();
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AvatarSubtitlesHighlightWordsAndClearOnStop()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-avatar-subtitle-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var speech = new FakeAnimatedSpeech();
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, speech: speech);
                var content = string.Join(" ", Enumerable.Repeat("earlier", 20)) + " **final** word.";
                var entry = new ChatEntry("Assistant", content);
                var speaking = vm.ToggleSpeechAsync(entry);
                await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.NotNull(vm.AvatarSubtitle);
                Assert.Equal("", vm.AvatarSubtitle.Current);

                var avatar = new AvatarWindow(new Border(), vm) { Width = 240, Height = 240 };
                avatar.Show();
                avatar.MouseMove(new Point(120, 120), RawInputModifiers.None);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                avatar.UpdateLayout();
                var speedPanel = avatar.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "VoiceSpeedPanel");
                var captionScroll = avatar.GetVisualDescendants().OfType<ScrollViewer>().Single(control => control.Name == "SubtitleScrollViewer");
                Assert.True(speedPanel.IsVisible);
                Assert.True(captionScroll.Bounds.Height > 0);
                Assert.True(speedPanel.Bounds.Bottom <= captionScroll.Bounds.Top);
                var spokenText = Assert.IsType<string>(speech.Spoken);
                Assert.DoesNotContain("*", spokenText);
                var start = spokenText.IndexOf("final", StringComparison.Ordinal);
                await Task.Run(() => speech.PublishWord(new SpeechWordProgress(start, 5, true)));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var subtitle = Assert.IsType<AvatarSubtitle>(vm.AvatarSubtitle);
                Assert.Equal("final", subtitle.Current);
                Assert.True(subtitle.IsApproximate);
                Assert.EndsWith(" word.", subtitle.After);
                Assert.True((subtitle.Before + subtitle.Current + subtitle.After).Length <= 96);
                Assert.Contains(avatar.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.IsVisible && block.Text == "Word highlighting is approximate");
                Assert.Contains(avatar.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Inlines?.OfType<Avalonia.Controls.Documents.Run>()
                        .Any(run => run.Text == "final" && run.FontWeight == FontWeight.Bold) == true);

                speech.PublishWord(new SpeechWordProgress(start, 5, false));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.False(vm.AvatarSubtitle!.IsApproximate);
                speech.PublishWord(new SpeechWordProgress(-1, 2, false));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal("final", vm.AvatarSubtitle!.Current);
                await vm.ToggleSpeechAsync(entry);
                await speaking;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Null(vm.AvatarSubtitle);
                avatar.Close();
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssistantReceivesPythonEnvironmentGuidanceWithOrWithoutWorkspace(bool useWorkspace)
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-python-guidance-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var provider = new ToolProvider("unknown_tool");
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, router: router,
                    secretStore: new FakeSecretStore())
                {
                    SelectedModel = "local:test",
                    SelectedMode = "Assistant",
                    Prompt = "Set up Python dependencies"
                };
                if (useWorkspace) vm.SetWorkspace(directory);
                await vm.SendPromptAsync();
                var instruction = Assert.Single(provider.Requests[0].Messages, message => message.Role == "system").Content;
                Assert.Contains("fresh process", instruction);
                Assert.Contains("Use tool results", instruction);
                Assert.Contains(useWorkspace ? "A workspace is selected" : "No workspace is selected", instruction);
                if (OperatingSystem.IsLinux())
                {
                    Assert.Contains("project-local virtual environment", instruction);
                    Assert.Contains("sudo pip", instruction);
                    Assert.Contains("externally managed", instruction);
                }
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task GpuPickerSelectsPersistsAndPreservesMissingDevice()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-gpu-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var telemetry = new FakeTelemetry();
                var vm = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore(), telemetry: telemetry);
                var window = new MainWindow(vm);
                window.Show();
                window.FindControl<Button>("SettingsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var combo = window.FindControl<ComboBox>("GpuCombo")!;
                Assert.Null(Assert.IsType<GpuChoice>(combo.SelectedItem).Id);
                combo.SelectedItem = vm.GpuChoices.Single(choice => choice.Name == "AMD GPU");
                Assert.Equal("pci:0000:09:00.0", telemetry.SelectedGpuId);
                Assert.Equal("GPU: 42%", vm.GpuText);
                Assert.Contains("AMD GPU", vm.GpuTooltip);
                await vm.SaveSettingsAsync();
                Assert.Equal(telemetry.SelectedGpuId, store.Load().SelectedGpuId);
                telemetry.Devices.RemoveAll(device => device.Vendor == "AMD");
                window.FindControl<Button>("RefreshGpusButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("pci:0000:09:00.0", telemetry.SelectedGpuId);
                Assert.StartsWith("Unavailable:", Assert.IsType<GpuChoice>(combo.SelectedItem).Name);
                Assert.Equal("GPU: --", vm.GpuText);
                window.Close();

                var nextTelemetry = new FakeTelemetry();
                nextTelemetry.Devices.RemoveAll(device => device.Vendor == "AMD");
                var restored = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore(), telemetry: nextTelemetry);
                await restored.RefreshGpuChoicesAsync();
                Assert.Equal("pci:0000:09:00.0", nextTelemetry.SelectedGpuId);
                Assert.StartsWith("Unavailable:", restored.SelectedGpu!.Name);
                Assert.Contains("no other GPU", restored.GpuSelectionStatus);
                restored.SelectedGpu = restored.GpuChoices.Single(choice => choice.Id is null);
                await restored.SaveSettingsAsync();
                Assert.Null(store.Load().SelectedGpuId);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RestoredConversationOpensAtBottomAndRespectsManualScrolling()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-start-scroll-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var saved = Enumerable.Range(1, 50)
                    .Select(i => System.Text.Json.JsonSerializer.Serialize(new { role = "assistant", content = $"Previous response {i}" }));
                await File.WriteAllLinesAsync(store.HistoryPath, saved);
                var vm = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore());
                var window = new MainWindow(vm);
                window.Show();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                window.UpdateLayout();
                var scroll = window.FindControl<ScrollViewer>("ChatScrollViewer")!;
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                Assert.InRange(Math.Abs(scroll.Offset.Y - (scroll.Extent.Height - scroll.Viewport.Height)), 0, 0.5);

                scroll.Offset = new Vector(0, 0);
                vm.Messages.Add(new ChatEntry("Assistant", "New response"));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                Assert.Equal(0, scroll.Offset.Y);
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task LongResponseCanScrollFullyIntoView()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-scroll-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, secretStore: new FakeSecretStore());
                var response = new ChatEntry("Assistant", string.Join("\n", Enumerable.Range(1, 80).Select(i => $"Response line {i}")));
                vm.Messages.Add(response);
                var window = new MainWindow(vm);
                window.Show();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var scroll = window.FindControl<ScrollViewer>("ChatScrollViewer")!;
                scroll.ScrollToEnd();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var card = window.GetVisualDescendants().OfType<Border>().Single(b => ReferenceEquals(b.DataContext, response) && b.Classes.Contains("chat-message"));
                var text = card.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                var bottom = text.TranslatePoint(new Point(0, text.Bounds.Height), scroll)!.Value.Y;
                Assert.True(bottom <= scroll.Bounds.Height + 0.5,
                    $"Response bottom {bottom}, scroll height {scroll.Bounds.Height}, offset {scroll.Offset.Y}, extent {scroll.Extent.Height}, viewport {scroll.Viewport.Height}.");
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AssistantResponsesUseReadableDarkGreenInBothThemes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-response-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var vm = new MainViewModel(new UiSettingsStore(directory), startBackground: false, secretStore: new FakeSecretStore());
                var response = vm.Messages[0];
                var user = new ChatEntry("You", "Hello");
                vm.Messages.Add(user);
                var window = new MainWindow(vm);
                window.Show();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var cards = window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("chat-message")).ToArray();
                var responseCard = cards.Single(b => ReferenceEquals(b.DataContext, response));
                var userCard = cards.Single(b => ReferenceEquals(b.DataContext, user));
                var responseText = responseCard.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    Application.Current!.RequestedThemeVariant = theme;
                    Assert.Equal(Color.Parse("#173F2B"), Assert.IsAssignableFrom<ISolidColorBrush>(responseCard.Background).Color);
                    Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(responseText.Foreground).Color);
                    Assert.NotEqual(Color.Parse("#173F2B"), (userCard.Background as ISolidColorBrush)?.Color);
                }
                window.Close();
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspacePersists_And_AttachmentsCanBeRemoved()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var vm = new MainViewModel(store, startBackground: false);
                vm.SetWorkspace(directory);
                Assert.Equal(directory, new UiSettingsStore(directory).Load().WorkspacePath);

                var path = Path.Combine(directory, "notes.txt");
                await File.WriteAllTextAsync(path, "example");
                await vm.AttachFileAsync(path);
                var window = new MainWindow(vm);
                window.Show();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var panel = window.FindControl<Border>("SettingsPanel")!;
                window.FindControl<Button>("SettingsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(panel.IsVisible);
                Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
                var light = Assert.IsAssignableFrom<ISolidColorBrush>(panel.Background);
                Assert.Equal(byte.MaxValue, light.Color.A);
                Assert.Equal(1, light.Opacity);
                Application.Current.RequestedThemeVariant = ThemeVariant.Dark;
                var dark = Assert.IsAssignableFrom<ISolidColorBrush>(panel.Background);
                Assert.Equal(byte.MaxValue, dark.Color.A);
                Assert.Equal(1, dark.Opacity);
                Assert.NotEqual(light.Color, dark.Color);
                var remove = window.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is GreenMan.Core.Interfaces.DocumentReadResult);
                remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(vm.Attachments);

                var input = window.FindControl<TextBox>("PromptInput")!;
                input.Focus();
                await window.Clipboard!.SetTextAsync("pasted text");
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
                await Task.Delay(50);
                Assert.Equal("pasted text", input.Text);

                var clipboardData = new DataObject();
                clipboardData.Set("image/png", new byte[] { 1, 2, 3 });
                await window.Clipboard.SetDataObjectAsync(clipboardData);
                Assert.Contains("image/png", await window.Clipboard.GetFormatsAsync());
                input.Focus();
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
                await Task.Delay(50);
                Assert.Equal("AQID", Assert.Single(vm.Attachments).Content);

                var storageFile = await window.StorageProvider.TryGetFileFromPathAsync(path);
                Assert.NotNull(storageFile);
                var filesData = new DataObject();
                filesData.Set(DataFormats.Files, new[] { storageFile });
                await window.Clipboard.SetDataObjectAsync(filesData);
                window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
                await Task.Delay(50);
                Assert.Contains(vm.Attachments, a => a.FileName == "notes.txt" && a.Content == "example");
                vm.Attachments.Clear();
                window.FindControl<Button>("SettingsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var dropPoint = input.TranslatePoint(new Point(input.Bounds.Width / 2, input.Bounds.Height / 2), window)!.Value;
                window.DragDrop(dropPoint, RawDragEventType.DragEnter, filesData, DragDropEffects.Copy, RawInputModifiers.None);
                window.DragDrop(dropPoint, RawDragEventType.DragOver, filesData, DragDropEffects.Copy, RawInputModifiers.None);
                window.DragDrop(dropPoint, RawDragEventType.Drop, filesData, DragDropEffects.Copy, RawInputModifiers.None);
                await Task.Delay(50);
                Assert.Contains(vm.Attachments, a => a.FileName == "notes.txt" && a.Content == "example");
                window.Close();

                var provider = new StreamingProvider();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var chat = new MainViewModel(store, startBackground: false, router)
                {
                    SelectedModel = "local:test",
                    Prompt = "hi"
                };
                var send = chat.SendPromptAsync();
                await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(chat.IsSending);
                Assert.Contains(chat.Messages, m => m.Role == "Thinking" && m.Content == "Checking");
                Assert.Contains(chat.Messages, m => m.Role == "Assistant" && m.Content == "Hello");
                chat.Prompt = "next";
                await chat.SendPromptAsync();
                Assert.Single(provider.Requests);
                provider.Continue.SetResult();
                await send;
                Assert.False(chat.IsSending);
                Assert.Equal("Speed: 5.0 tk/s", chat.TokenRate);
                Assert.Contains(chat.Messages, m => m.Role == "Assistant" && m.Content == "Hello world");
                await chat.SendPromptAsync();
                Assert.Equal("Hello world", provider.Requests[1].Messages.Last(m => m.Role == "assistant").Content);
                Assert.DoesNotContain(provider.Requests[1].Messages, m => m.Content == "Checking");

                var cancelProvider = new StreamingProvider();
                var cancelRouter = new ProviderRouter();
                cancelRouter.Register(ProviderKind.Local, cancelProvider);
                var cancelChat = new MainViewModel(store, startBackground: false, cancelRouter)
                {
                    SelectedModel = "local:test",
                    Prompt = "stop this"
                };
                var cancelWindow = new MainWindow(cancelChat);
                cancelWindow.Show();
                var pending = cancelChat.SendPromptAsync();
                await cancelProvider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(AvatarState.Thinking, cancelChat.AvatarActivity);
                var stop = cancelWindow.FindControl<Button>("StopButton")!;
                Assert.True(stop.IsVisible);
                stop.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(AvatarState.Idle, cancelChat.AvatarActivity);
                Assert.False(cancelChat.IsSending);
                Assert.False(stop.IsVisible);
                Assert.Contains(cancelChat.Messages, m => m.Role == "Activity" && m.Content == "Request stopped.");
                Assert.DoesNotContain(cancelChat.Messages, m => m.Role == "Assistant" && m.Content == "Hello" && m.IncludeInHistory);
                cancelWindow.Close();

                foreach (var approve in new[] { false, true })
                {
                    var toolProvider = new ToolProvider();
                    var toolRouter = new ProviderRouter();
                    toolRouter.Register(ProviderKind.Local, toolProvider);
                    var toolChat = new MainViewModel(store, startBackground: false, toolRouter)
                    {
                        SelectedModel = "local:test",
                        SelectedMode = "Assistant",
                        RecordApprovedActions = true,
                        Prompt = "run a command"
                    };
                    var toolWindow = new MainWindow(toolChat);
                    toolWindow.Show();
                    var toolSend = toolChat.SendPromptAsync();
                    async Task WaitForApproval()
                    {
                        while (!toolChat.IsApprovalVisible)
                            await Task.Delay(10);
                    }
                    await WaitForApproval().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Contains("echo greenman", toolChat.ApprovalText);
                    Assert.Contains(directory, toolChat.ApprovalText);
                    Assert.Contains("Redaction is best-effort", toolChat.ApprovalText);
                    Assert.Contains("will be saved", toolChat.ApprovalText);
                    var button = toolWindow.FindControl<Button>(approve ? "ApproveButton" : "RejectButton")!;
                    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await toolSend.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.False(toolChat.IsApprovalVisible);
                    Assert.Contains(approve ? "greenman" : "rejected", toolProvider.Requests[1].Messages[^1].Content);
                    Assert.Contains(toolChat.Messages, m => m.Role == "Assistant" && m.Content == "finished");
                    if (approve)
                    {
                        var line = Assert.Single(await File.ReadAllLinesAsync(store.DatasetPath));
                        using var recorded = System.Text.Json.JsonDocument.Parse(line);
                        Assert.Equal("run_shell_command", recorded.RootElement.GetProperty("tool").GetString());
                    }
                    else
                        Assert.False(File.Exists(store.DatasetPath));
                    toolWindow.Close();
                }

                foreach (var approve in new[] { false, true })
                {
                    await File.WriteAllTextAsync(path, "original\n");
                    var arguments = System.Text.Json.JsonSerializer.Serialize(new { path = "notes.txt", content = "updated\n" });
                    var fileProvider = new ToolProvider("write_file", arguments);
                    var fileRouter = new ProviderRouter();
                    fileRouter.Register(ProviderKind.Local, fileProvider);
                    var fileChat = new MainViewModel(store, startBackground: false, fileRouter)
                    {
                        SelectedModel = "local:test",
                        SelectedMode = "Assistant",
                        Prompt = "update the file"
                    };
                    var fileWindow = new MainWindow(fileChat);
                    fileWindow.Show();
                    var fileSend = fileChat.SendPromptAsync();
                    async Task WaitForFileApproval()
                    {
                        while (!fileChat.IsApprovalVisible)
                            await Task.Delay(10);
                    }
                    await WaitForFileApproval().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Contains(path, fileChat.ApprovalText);
                    Assert.Contains("-original", fileChat.ApprovalText);
                    Assert.Contains("+updated", fileChat.ApprovalText);
                    Assert.Equal("original\n", await File.ReadAllTextAsync(path));
                    fileWindow.FindControl<Button>(approve ? "ApproveButton" : "RejectButton")!
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await fileSend.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Equal(approve ? "updated\n" : "original\n", await File.ReadAllTextAsync(path));
                    fileWindow.Close();
                }

                await File.WriteAllTextAsync(path, "original\n");
                var autoProvider = new ToolProvider("write_file",
                    System.Text.Json.JsonSerializer.Serialize(new { path = "notes.txt", content = "updated\n" }));
                var autoRouter = new ProviderRouter();
                autoRouter.Register(ProviderKind.Local, autoProvider);
                var autoChat = new MainViewModel(store, startBackground: false, autoRouter)
                {
                    SelectedModel = "local:test",
                    SelectedMode = "Autopilot",
                    Prompt = "update the file"
                };
                await autoChat.SendPromptAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("updated\n", await File.ReadAllTextAsync(path));
                Assert.Contains(autoChat.Messages, m => m.Content.StartsWith("Autopilot approved write_file", StringComparison.Ordinal));

                foreach (var approve in new[] { false, true })
                {
                    var screenProvider = new ToolProvider("capture_screen", "{}");
                    var screenRouter = new ProviderRouter();
                    screenRouter.Register(ProviderKind.Local, screenProvider);
                    var screen = new FakeScreenCapture();
                    var screenChat = new MainViewModel(store, startBackground: false, screenRouter, screen)
                    {
                        SelectedModel = "local:test",
                        SelectedMode = "Assistant",
                        Prompt = "describe the screen"
                    };
                    var screenWindow = new MainWindow(screenChat);
                    screenWindow.Show();
                    var screenSend = screenChat.SendPromptAsync();
                    async Task WaitForScreenApproval()
                    {
                        while (!screenChat.IsApprovalVisible)
                            await Task.Delay(10);
                    }
                    await WaitForScreenApproval().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Contains("cannot be redacted", screenChat.ApprovalText);
                    Assert.Contains("local", screenChat.ApprovalText);
                    Assert.Equal(0, screen.Calls);
                    screenWindow.FindControl<Button>(approve ? "ApproveButton" : "RejectButton")!
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await screenSend.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Equal(approve ? 1 : 0, screen.Calls);
                    Assert.Equal(approve, screenProvider.Requests[1].Messages.Any(m => m.Images is { Count: > 0 }));
                    screenWindow.Close();
                }

                var pendingProvider = new ToolProvider();
                var pendingRouter = new ProviderRouter();
                pendingRouter.Register(ProviderKind.Local, pendingProvider);
                var pendingChat = new MainViewModel(store, startBackground: false, pendingRouter)
                {
                    SelectedModel = "local:test",
                    SelectedMode = "Assistant",
                    Prompt = "stop before approval"
                };
                var pendingWindow = new MainWindow(pendingChat);
                pendingWindow.Show();
                var pendingSend = pendingChat.SendPromptAsync();
                async Task WaitForPendingApproval()
                {
                    while (!pendingChat.IsApprovalVisible)
                        await Task.Delay(10);
                }
                await WaitForPendingApproval().WaitAsync(TimeSpan.FromSeconds(5));
                pendingWindow.FindControl<Button>("StopButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await pendingSend.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(pendingChat.IsApprovalVisible);
                Assert.Single(pendingProvider.Requests);
                Assert.Contains(pendingChat.Messages, m => m.Role == "Activity" && m.Content == "Request stopped.");
                pendingWindow.Close();

                var streamingProvider = new StreamingToolProvider();
                var streamingRouter = new ProviderRouter();
                streamingRouter.Register(ProviderKind.Local, streamingProvider);
                var streamingChat = new MainViewModel(store, startBackground: false, streamingRouter)
                {
                    SelectedModel = "local:test",
                    SelectedMode = "Assistant",
                    Prompt = "stream this"
                };
                var streamingSend = streamingChat.SendPromptAsync();
                await streamingProvider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Contains(streamingChat.Messages, m => m.Role == "Thinking" && m.Content == "Considering");
                Assert.Contains(streamingChat.Messages, m => m.Role == "Assistant" && m.Content == "Part" && !m.IncludeInHistory);
                streamingProvider.Continue.SetResult();
                await streamingSend.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Single(streamingChat.Messages, m => m.Role == "Assistant" && m.Content == "Partial" && m.IncludeInHistory);
                Assert.Equal("Speed: 5.0 tk/s", streamingChat.TokenRate);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PiperVoicePickerDiscoversSelectsAndPersistsLocalModels()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-voices-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var first = Path.Combine(directory, "first.onnx");
            var second = Path.Combine(directory, "second.onnx");
            var incomplete = Path.Combine(directory, "incomplete.onnx");
            foreach (var path in new[] { first, second, incomplete }) File.WriteAllText(path, "");
            File.WriteAllText(first + ".json", "{}");
            File.WriteAllText(second + ".json", "{}");

            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var vm = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore())
                {
                    PiperModelPath = first
                };
                var window = new MainWindow(vm);
                window.Show();
                window.FindControl<Button>("SettingsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var picker = window.FindControl<ComboBox>("PiperVoiceCombo")!;
                Assert.Equal(first, Assert.IsType<PiperVoice>(picker.SelectedItem).Path);
                Assert.Contains(vm.PiperVoices, voice => voice.Path == second);
                Assert.DoesNotContain(vm.PiperVoices, voice => voice.Path == incomplete);

                picker.SelectedItem = vm.PiperVoices.Single(voice => voice.Path == second);
                Assert.Equal(second, vm.PiperModelPath);
                await vm.SaveSettingsAsync();
                Assert.Equal(second, store.Load().PiperModelPath);

                window.FindControl<Button>("RefreshPiperVoicesButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(second, Assert.IsType<PiperVoice>(picker.SelectedItem).Path);
                picker.SelectedItem = vm.PiperVoices.Single(voice => voice.Path == "");
                Assert.Equal("", vm.PiperModelPath);
                window.Close();

                var restored = new MainViewModel(store, startBackground: false, secretStore: new FakeSecretStore());
                restored.RefreshPiperVoices();
                Assert.Equal(second, restored.SelectedPiperVoice!.Path);

                File.Delete(second);
                restored.RefreshPiperVoices();
                Assert.Equal(second, restored.SelectedPiperVoice!.Path);
                Assert.StartsWith("Configured:", restored.SelectedPiperVoice.Label);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SpeechControlsAndMicrophonePreservePromptAndStopCleanly()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-audio-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(TestApplication));
            await session.Dispatch(async () =>
            {
                var store = new UiSettingsStore(directory);
                var speech = new FakeSpeech();
                var recorder = new FakeRecorder();
                var transcriber = new FakeTranscriber();
                var vm = new MainViewModel(store, startBackground: false, speech: speech,
                    audioRecorder: recorder, speechToText: transcriber, secretStore: new FakeSecretStore())
                {
                    Prompt = "existing",
                    AutoSpeak = true,
                    PiperModelPath = "/voice.onnx",
                    WhisperExecutable = "/whisper-cli",
                    WhisperModelPath = "/model.bin"
                };
                await vm.SaveSettingsAsync();
                var saved = store.Load();
                Assert.True(saved.AutoSpeak);
                Assert.Equal("/voice.onnx", saved.PiperModelPath);
                Assert.Equal("/whisper-cli", saved.WhisperExecutable);
                Assert.Equal("/model.bin", saved.WhisperModelPath);
                var window = new MainWindow(vm);
                window.Show();
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
                var entry = vm.Messages[0];
                Assert.Equal(AvatarState.Idle, vm.AvatarActivity);
                var speak = window.GetVisualDescendants().OfType<Button>().Single(button => ReferenceEquals(button.Tag, entry));
                speak.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(AvatarState.Speaking, vm.AvatarActivity);
                Assert.True(entry.IsSpeaking);
                Assert.Equal("Green Man is ready.", speech.Spoken);
                speak.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                async Task WaitForSpeechToStop()
                {
                    while (entry.IsSpeaking) await Task.Delay(10);
                }
                await WaitForSpeechToStop().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(AvatarState.Idle, vm.AvatarActivity);

                speak.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(entry.IsSpeaking);
                var mic = window.FindControl<Button>("MicrophoneButton")!;
                Avalonia.Media.Color? MicBackground() => (mic.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Presenters.ContentPresenter>().First().Background as ISolidColorBrush)?.Color;
                var originalBackground = MicBackground();
                mic.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await recorder.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsRecording);
                Assert.Equal(Color.Parse("#D92D20"), MicBackground());
                Assert.Equal(AvatarState.Listening, vm.AvatarActivity);
                Assert.False(entry.IsSpeaking);
                speak.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Contains(vm.Messages, message => message.Content.Contains("Stop the microphone before playing speech."));
                Assert.False(vm.CanSend);
                Assert.Equal("Stop mic", vm.MicrophoneLabel);
                mic.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await transcriber.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(originalBackground, MicBackground());
                async Task WaitForTranscription()
                {
                    while (vm.IsRecording || vm.IsTranscribing) await Task.Delay(10);
                }
                await WaitForTranscription().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("existing recognized speech", vm.Prompt);
                Assert.False(File.Exists(recorder.Path));
                Assert.True(vm.CanSend);
                window.Close();

                var provider = new StreamingProvider();
                provider.Continue.SetResult();
                var router = new ProviderRouter();
                router.Register(ProviderKind.Local, provider);
                var autoSpeech = new FakeSpeech();
                var chat = new MainViewModel(store, startBackground: false, router: router, speech: autoSpeech)
                {
                    SelectedModel = "local:test",
                    Prompt = "hello",
                    AutoSpeak = true
                };
                await chat.SendPromptAsync();
                await autoSpeech.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("Hello world", autoSpeech.Spoken);
                chat.StopAudio();

                var cancellingRecorder = new FakeRecorder();
                var cancellingTranscriber = new FakeTranscriber(waitForCancellation: true);
                var cancelling = new MainViewModel(store, startBackground: false,
                    audioRecorder: cancellingRecorder, speechToText: cancellingTranscriber);
                var record = cancelling.ToggleMicrophoneAsync();
                await cancellingRecorder.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await cancelling.ToggleMicrophoneAsync();
                await cancellingTranscriber.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(AvatarState.Thinking, cancelling.AvatarActivity);
                Assert.Equal("Cancel transcription", cancelling.MicrophoneLabel);
                await cancelling.ToggleMicrophoneAsync();
                await record.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(AvatarState.Idle, cancelling.AvatarActivity);
                Assert.Empty(cancelling.Prompt);
                Assert.False(File.Exists(cancellingRecorder.Path));
                Assert.Contains(cancelling.Messages, m => m.Content == "Transcription cancelled.");
                cancelling.StopAudio();

                var missingRecorder = new FakeRecorder();
                var missing = new MainViewModel(store, startBackground: false, audioRecorder: missingRecorder);
                await missing.ToggleMicrophoneAsync();
                Assert.False(missing.IsRecording);
                Assert.False(missingRecorder.Started.Task.IsCompleted);
                Assert.Contains(missing.Messages, m => m.Content.Contains("whisper-cli was not found", StringComparison.Ordinal));
                missing.StopAudio();

                var closingRecorder = new FakeRecorder();
                var closingTranscriber = new FakeTranscriber();
                var closing = new MainViewModel(store, startBackground: false,
                    audioRecorder: closingRecorder, speechToText: closingTranscriber);
                var closingWindow = new MainWindow(closing);
                closingWindow.Show();
                var closingRecord = closing.ToggleMicrophoneAsync();
                await closingRecorder.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                closingWindow.Close();
                await closingRecord.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(closingTranscriber.Started.Task.IsCompleted);
                Assert.False(File.Exists(closingRecorder.Path));
                return true;
            }, CancellationToken.None);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
