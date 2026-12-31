using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using GreenMan.Platform.Linux;
using Tmds.DBus.Protocol;
using Xunit;

namespace GreenMan.Core.Tests;

public class WindowToolTests
{
    [Fact]
    public async Task ReadOnlyActionsRunWithoutApprovalButMutationsRequireIt()
    {
        var manager = new FakeWindowManager();
        var executor = new WindowToolExecutor(manager);
        var list = await executor.PrepareAsync(new ToolCall("1", "list_windows", "{}"), default);
        Assert.False(list.RequiresApproval);
        Assert.Contains("Editor", (await list.ExecuteAsync(default)).Text);

        var move = await executor.PrepareAsync(new ToolCall("2", "move_window",
            """{"window_id":"42","x":-10,"y":20,"width":800,"height":600}"""), default);
        Assert.True(move.RequiresApproval);
        Assert.Contains("Editor", move.Preview.Target);
        Assert.Contains("-10, 20", move.Preview.Target);
        Assert.Equal(0, manager.Mutations);
        Assert.Equal("Window action requested.", (await move.ExecuteAsync(default)).Text);
        Assert.Equal(1, manager.Mutations);
        Assert.Equal((-10, 20, 800, 600), manager.LastPosition);
    }

    [Fact]
    public async Task RefusesActionWhenWindowChangesAfterApproval()
    {
        var manager = new FakeWindowManager();
        var executor = new WindowToolExecutor(manager);
        var action = await executor.PrepareAsync(new ToolCall("1", "close_window", """{"window_id":"42"}"""), default);
        manager.Title = "Different window";

        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ExecuteAsync(default));
        Assert.Equal(0, manager.Mutations);
    }

    [Fact]
    public async Task GnomeClientUsesExpectedDbusMessages()
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(address)) return;
        using var service = new Connection(address);
        await service.ConnectAsync();
        var handler = new FakeWindowService();
        service.AddMethodHandler(handler);
        var client = new GnomeDBusWindowManager(destination: service.UniqueName);

        var window = Assert.Single(await client.ListWindowsAsync());
        Assert.Equal("42", window.Id);
        Assert.Equal("Editor", window.Title);
        Assert.True(await client.MoveWindowAsync("42", -1, 2, 800, 600));
        Assert.Equal(("42", -1, 2, 800, 600), handler.Move);
        Assert.True(await client.FocusWindowAsync("42"));
        Assert.True(await client.CloseWindowAsync("42"));
    }

    private sealed class FakeWindowManager : IWindowManager
    {
        public string Title { get; set; } = "Editor";
        public int Mutations { get; private set; }
        public (int, int, int, int) LastPosition { get; private set; }
        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WindowInfo>>([new("42", Title, "editor", true, 123)]);
        public Task<bool> FocusWindowAsync(string id, CancellationToken cancellationToken = default)
        {
            Mutations++;
            return Task.FromResult(true);
        }
        public Task<bool> MoveWindowAsync(string id, int x, int y, int width, int height, CancellationToken cancellationToken = default)
        {
            Mutations++;
            LastPosition = (x, y, width, height);
            return Task.FromResult(true);
        }
        public Task<bool> CloseWindowAsync(string id, CancellationToken cancellationToken = default)
        {
            Mutations++;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeWindowService : IMethodHandler
    {
        public string Path => "/org/greenman/Windows";
        public bool HandlesChildPaths => false;
        public (string, int, int, int, int) Move { get; private set; }
        public bool RunMethodHandlerSynchronously(Message message) => true;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var request = context.Request;
            if (request.MemberAsString == "ListWindows")
            {
                using var writer = context.CreateReplyWriter("s");
                writer.WriteString("""[{"id":"42","title":"Editor","appName":"editor","isFocused":true,"processId":123}]""");
                context.Reply(writer.CreateMessage());
            }
            else
            {
                var reader = request.GetBodyReader();
                var id = reader.ReadString();
                if (request.MemberAsString == "MoveWindow")
                    Move = (id, reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                using var writer = context.CreateReplyWriter("b");
                writer.WriteBool(true);
                context.Reply(writer.CreateMessage());
            }
            return ValueTask.CompletedTask;
        }
    }
}
