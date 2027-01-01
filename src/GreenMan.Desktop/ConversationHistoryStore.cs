using System.Text;
using System.Text.Json;
using GreenMan.Core.Interfaces;

namespace GreenMan.Desktop;

internal sealed class ConversationHistoryStore(string path)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private const string ImageNotice = "\n[Image attachment was not retained in saved history.]";

    public IReadOnlyList<ChatMessage> Load()
    {
        using var fileLock = AcquireLock();
        if (!File.Exists(path)) return [];
        var messages = new List<ChatMessage>();
        foreach (var line in File.ReadLines(path))
        {
            var item = JsonSerializer.Deserialize<SavedMessage>(line, Options)
                ?? throw new InvalidDataException("A saved conversation entry is empty.");
            if (item.Role is not ("user" or "assistant") || item.Content is null)
                throw new InvalidDataException("A saved conversation entry is invalid.");
            messages.Add(new ChatMessage(item.Role, item.Content));
        }
        return messages;
    }

    public void Append(ChatMessage message)
    {
        if (message.Role is not ("user" or "assistant"))
            throw new ArgumentException("Only user and assistant messages can be saved.", nameof(message));
        var content = message.Content + (message.Images is { Count: > 0 } ? ImageNotice : "");
        var line = JsonSerializer.Serialize(new SavedMessage(message.Role, content), Options) + "\n";
        using var fileLock = AcquireLock();
        var options = new FileStreamOptions
        {
            Mode = FileMode.Append,
            Access = FileAccess.Write,
            Share = FileShare.Read
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(path, options);
        var bytes = Encoding.UTF8.GetBytes(line);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    public void Clear()
    {
        using var fileLock = AcquireLock();
        File.Delete(path);
    }

    private FileStream AcquireLock()
    {
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path + ".lock", options);
    }

    private sealed record SavedMessage(string Role, string Content);
}
