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
            await Continue.Task;
            await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, " world"));
            return new ChatResponseMetrics(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1),
                3, 10, Kind, "test", "Hello world", 5);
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
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
