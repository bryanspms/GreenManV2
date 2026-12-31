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

    public sealed class TestApplication
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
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
                var stop = cancelWindow.FindControl<Button>("StopButton")!;
                Assert.True(stop.IsVisible);
                stop.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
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
}
