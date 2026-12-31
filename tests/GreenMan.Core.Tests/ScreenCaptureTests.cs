using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using GreenMan.Platform.Linux;
using Tmds.DBus.Protocol;
using Xunit;

namespace GreenMan.Core.Tests;

public class ScreenCaptureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CaptureRequiresApprovalAndOnlyApprovedImagesReachModel(bool approve)
    {
        var capture = new FakeCapture();
        var provider = new FakeProvider();
        var router = new ProviderRouter();
        router.Register(ProviderKind.Local, provider);
        var recordings = new List<string>();
        ToolApproval? preview = null;
        var result = await new AssistantOrchestrator(router, new ScreenCaptureToolExecutor(capture)).RunAsync(
            new LlmRequest("local:test", [new ChatMessage("user", "What is on my screen?")]),
            (approval, _) => { preview = approval; return Task.FromResult(approve); },
            recordApproved: (_, _, _, text, _) => { recordings.Add(text); return Task.CompletedTask; });

        Assert.Equal("done", result);
        Assert.Contains("cannot be redacted", preview!.Target);
        Assert.Equal(approve ? 1 : 0, capture.Calls);
        var history = provider.Requests[1].Messages;
        var tool = Assert.Single(history, m => m.Role == "tool");
        Assert.Contains(approve ? "captured" : "rejected", tool.Content);
        if (approve)
        {
            var imageMessage = Assert.Single(history, m => m.Images is { Count: > 0 });
            Assert.Equal("user", imageMessage.Role);
            Assert.Equal(FakeCapture.Image.Base64Data, Assert.Single(imageMessage.Images!).Base64Data);
            Assert.Single(recordings);
            Assert.DoesNotContain(FakeCapture.Image.Base64Data, recordings[0]);
        }
        else
        {
            Assert.DoesNotContain(history, m => m.Images is { Count: > 0 });
            Assert.Empty(recordings);
        }
    }

    [Fact]
    public async Task CaptureRejectsUnexpectedArguments()
    {
        var tool = new ScreenCaptureToolExecutor(new FakeCapture());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            tool.PrepareAsync(new ToolCall("1", "capture_screen", """{"path":"file"}"""), default));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public async Task PortalResponseReturnsImageOrDenial(uint responseCode)
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(address)) return;
        var directory = Path.Combine(Path.GetTempPath(), "greenman-portal-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "screenshot.png");
        byte[] image = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3];
        try
        {
            await File.WriteAllBytesAsync(file, image);
            using var service = new Connection(address);
            await service.ConnectAsync();
            var handler = new FakePortal(service, new Uri(file).AbsoluteUri, responseCode);
            service.AddMethodHandler(handler);
            var capture = new PortalScreenCapture(address, service.UniqueName);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (responseCode == 0)
            {
                var result = await capture.CaptureAsync(timeout.Token);
                Assert.Equal("image/png", result.MediaType);
                Assert.Equal(image, Convert.FromBase64String(result.Base64Data));
            }
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => capture.CaptureAsync(timeout.Token));
            Assert.True(handler.Interactive);
        }
        finally { File.Delete(file); Directory.Delete(directory); }
    }

    [Fact]
    public async Task CancellingPortalRequestClosesItsDialog()
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(address)) return;
        using var service = new Connection(address);
        await service.ConnectAsync();
        var handler = new FakePortal(service, "file:///unused.png", 0, emitResponse: false);
        service.AddMethodHandler(handler);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = new PortalScreenCapture(address, service.UniqueName).CaptureAsync(cancellation.Token);
        await handler.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await handler.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private sealed class FakeCapture : IScreenCapture
    {
        public static ChatImage Image { get; } = new("image/png", "Z3JlZW5tYW4=");
        public int Calls { get; private set; }
        public Task<ChatImage> CaptureAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(Image);
        }
    }

    private sealed class FakeProvider : ILlmProvider
    {
        public ProviderKind Kind => ProviderKind.Local;
        public List<LlmRequest> Requests { get; } = [];
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ToolCallCompletion> CompleteWithToolsAsync(LlmRequest request, IReadOnlyList<ToolSpec>? tools = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request with { Messages = request.Messages.ToArray() });
            return Task.FromResult(Requests.Count == 1
                ? new ToolCallCompletion(null, [new ToolCall("1", "capture_screen", "{}")], "test", TimeSpan.Zero)
                : new ToolCallCompletion("done", [], "test", TimeSpan.Zero));
        }
    }

    private sealed class FakePortal(Connection connection, string uri, uint responseCode, bool emitResponse = true) : IMethodHandler
    {
        public string Path => "/org/freedesktop/portal/desktop";
        public bool HandlesChildPaths => true;
        public bool Interactive { get; private set; }
        public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var request = context.Request;
            var reader = request.GetBodyReader();
            _ = reader.ReadString();
            var options = reader.ReadDictionaryOfStringToVariantValue();
            Interactive = options["interactive"].GetBool();
            var token = options["handle_token"].GetString();
            var sender = request.SenderAsString!.TrimStart(':').Replace('.', '_');
            var path = $"{Path}/request/{sender}/{token}";
            connection.AddMethodHandler(new FakeRequest(path, Closed));
            using (var reply = context.CreateReplyWriter("o"))
            {
                reply.WriteObjectPath(new ObjectPath(path));
                context.Reply(reply.CreateMessage());
            }
            Requested.TrySetResult();
            if (!emitResponse) return ValueTask.CompletedTask;
            using var signal = connection.GetMessageWriter();
            signal.WriteSignalHeader(path: path, @interface: "org.freedesktop.portal.Request", member: "Response", signature: "ua{sv}");
            signal.WriteUInt32(responseCode);
            var dict = signal.WriteDictionaryStart();
            signal.WriteDictionaryEntryStart();
            signal.WriteString("uri");
            signal.WriteVariant(VariantValue.String(uri));
            signal.WriteDictionaryEnd(dict);
            Assert.True(connection.TrySendMessage(signal.CreateMessage()));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRequest(string path, TaskCompletionSource closed) : IMethodHandler
    {
        public string Path => path;
        public bool HandlesChildPaths => false;
        public bool RunMethodHandlerSynchronously(Message message) => true;
        public ValueTask HandleMethodAsync(MethodContext context)
        {
            using var reply = context.CreateReplyWriter(null);
            context.Reply(reply.CreateMessage());
            closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
