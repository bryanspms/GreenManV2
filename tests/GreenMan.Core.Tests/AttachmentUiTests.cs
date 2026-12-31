using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.VisualTree;
using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Desktop;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class AttachmentUiTests
{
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

    private sealed class FakeAnimatedSpeech : ITextToSpeechService, ISpeechAnimationSource
    {
        public event Action<AvatarLipSyncFrame>? LipSyncFrame;
        public event Action<bool>? LipSyncAvailable;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task SpeakAsync(string text, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        public void Publish(AvatarLipSyncFrame frame, bool available)
        {
            LipSyncAvailable?.Invoke(available);
            LipSyncFrame?.Invoke(frame);
        }
    }

    private sealed class FakeRecorder : IAudioRecorder
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Path { get; private set; }
        public async Task RecordAsync(string outputPath, CancellationToken stopToken)
        {
            Path = outputPath;
            Started.TrySetResult();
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
                mic.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await recorder.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(vm.IsRecording);
                Assert.Equal(AvatarState.Listening, vm.AvatarActivity);
                Assert.False(entry.IsSpeaking);
                speak.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Contains(vm.Messages, message => message.Content.Contains("Stop the microphone before playing speech."));
                Assert.False(vm.CanSend);
                Assert.Equal("Stop mic", vm.MicrophoneLabel);
                mic.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await transcriber.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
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
