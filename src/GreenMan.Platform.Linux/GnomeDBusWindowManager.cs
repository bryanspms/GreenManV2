using System.Text.Json;
using GreenMan.Core.Interfaces;
using Tmds.DBus.Protocol;

namespace GreenMan.Platform.Linux;

public sealed class GnomeDBusWindowManager : IWindowManager
{
    public const string ServiceName = "org.greenman.Windows";
    private const string ObjectPath = "/org/greenman/Windows";
    private const string InterfaceName = "org.greenman.Windows";
    private readonly Connection? _connection;
    private readonly string _destination;

    public GnomeDBusWindowManager(Connection? connection = null, string? destination = null)
    {
        _connection = connection;
        _destination = destination ?? ServiceName;
    }

    public async Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken = default)
    {
        var json = await CallAsync("ListWindows", null, [], message => message.GetBodyReader().ReadString(), cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<WindowInfo[]>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("GNOME returned an invalid window list.");
    }

    public Task<bool> FocusWindowAsync(string windowId, CancellationToken cancellationToken = default) =>
        CallAsync("FocusWindow", "s", [windowId], message => message.GetBodyReader().ReadBool(), cancellationToken);

    public Task<bool> MoveWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken = default)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Window dimensions must be positive.");
        return CallAsync("MoveWindow", "siiii", [windowId, x, y, width, height],
            message => message.GetBodyReader().ReadBool(), cancellationToken);
    }

    public Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken = default) =>
        CallAsync("CloseWindow", "s", [windowId], message => message.GetBodyReader().ReadBool(), cancellationToken);

    private async Task<T> CallAsync<T>(string member, string? signature, object[] arguments,
        Func<Message, T> read, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var connection = _connection ?? Connection.Session;
            MessageBuffer message;
            using (var writer = connection.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(destination: _destination, path: ObjectPath, @interface: InterfaceName,
                    member: member, signature: signature);
                foreach (var argument in arguments)
                {
                    if (argument is string text) writer.WriteString(text);
                    else if (argument is int number) writer.WriteInt32(number);
                    else throw new ArgumentException("Unsupported D-Bus argument.", nameof(arguments));
                }
                message = writer.CreateMessage();
            }
            return await connection.CallMethodAsync(message, (reply, _) => read(reply))
                .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusException or ConnectException)
        {
            throw new IOException("GNOME window bridge is unavailable. Install and enable greenman-windows@greenman.local.", ex);
        }
    }
}
