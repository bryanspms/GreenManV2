using GreenMan.Core.Interfaces;
using Tmds.DBus.Protocol;

namespace GreenMan.Platform.Linux;

public sealed class PortalScreenCapture(string? busAddress = null, string? destination = null) : IScreenCapture
{
    private const string Portal = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string RequestInterface = "org.freedesktop.portal.Request";
    private const int MaxBytes = 20 * 1024 * 1024;
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];

    public async Task<ChatImage> CaptureAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The desktop portal requires Linux.");
        cancellationToken.ThrowIfCancellationRequested();
        var address = busAddress ?? Address.Session ?? throw new IOException("No desktop session bus is available.");
        var service = destination ?? Portal;
        using var connection = new Connection(address);
        try
        {
            await connection.ConnectAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            var sender = connection.UniqueName ?? throw new IOException("Could not identify the desktop portal connection.");
            var token = "greenman_" + Guid.NewGuid().ToString("N");
            var requestPath = $"{PortalPath}/request/{sender.TrimStart(':').Replace('.', '_')}/{token}";
            var response = new TaskCompletionSource<(uint Code, string? Uri)>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = await connection.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Sender = service, Path = requestPath, Interface = RequestInterface, Member = "Response" },
                (message, _) =>
                {
                    var reader = message.GetBodyReader();
                    var code = reader.ReadUInt32();
                    var values = reader.ReadDictionaryOfStringToVariantValue();
                    return (code, values.TryGetValue("uri", out var uri) && uri.Type == VariantValueType.String ? uri.GetString() : null);
                },
                (error, value, _, _) =>
                {
                    if (error is not null) response.TrySetException(error);
                    else response.TrySetResult(value);
                }, ObserverFlags.None).ConfigureAwait(false);

            var requested = false;
            var closePath = requestPath;
            try
            {
                MessageBuffer request;
                using (var writer = connection.GetMessageWriter())
                {
                    writer.WriteMethodCallHeader(destination: service, path: PortalPath,
                        @interface: "org.freedesktop.portal.Screenshot", member: "Screenshot", signature: "sa{sv}");
                    writer.WriteString("");
                    var dict = writer.WriteDictionaryStart();
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("handle_token");
                    writer.WriteVariant(VariantValue.String(token));
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString("interactive");
                    writer.WriteVariant(VariantValue.Bool(true));
                    writer.WriteDictionaryEnd(dict);
                    request = writer.CreateMessage();
                }
                requested = true;
                var returnedPath = await connection.CallMethodAsync(request, (message, _) => message.GetBodyReader().ReadObjectPathAsString())
                    .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                closePath = returnedPath;
                if (returnedPath != requestPath)
                    throw new IOException("The desktop portal returned an unexpected request handle.");
                var (code, location) = await response.Task.WaitAsync(TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
                requested = false;
                if (code != 0) throw new InvalidOperationException("Screen capture was cancelled or denied by the desktop portal.");
                if (!Uri.TryCreate(location, UriKind.Absolute, out var uri) || !uri.IsFile ||
                    (!string.IsNullOrEmpty(uri.Host) && uri.Host != "localhost"))
                    throw new InvalidDataException("The desktop portal returned an invalid screenshot location.");
                return await ReadImageAsync(uri.LocalPath, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (requested)
                {
                    MessageBuffer close;
                    using (var writer = connection.GetMessageWriter())
                    {
                        writer.WriteMethodCallHeader(destination: service, path: closePath, @interface: RequestInterface, member: "Close");
                        close = writer.CreateMessage();
                    }
                    try
                    {
                        await connection.CallMethodAsync(close).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    }
                    catch (DBusException ex) when (ex.ErrorName is "org.freedesktop.DBus.Error.UnknownMethod" or "org.freedesktop.DBus.Error.UnknownObject")
                    {
                        // The portal has already closed the request.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is DBusException or ConnectException or DisconnectedException)
        {
            throw new IOException("The desktop screenshot portal is unavailable.", ex);
        }
    }

    private static async Task<ChatImage> ReadImageAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.Asynchronous);
        if (stream.Length > MaxBytes) throw new InvalidDataException("Screenshot exceeds the 20 MiB limit.");
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + read > MaxBytes) throw new InvalidDataException("Screenshot exceeds the 20 MiB limit.");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        if (!bytes.AsSpan().StartsWith(PngSignature)) throw new InvalidDataException("The portal screenshot is not a PNG image.");
        return new ChatImage("image/png", Convert.ToBase64String(bytes));
    }
}
