using System.Globalization;
using System.Text.Json;

namespace GreenMan.Desktop;

internal sealed class PersistentMemoryStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public IReadOnlyList<string> Load()
    {
        using var fileLock = AcquireLock();
        return LoadLocked();
    }

    public void Remember(string fact)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fact);
        using var fileLock = AcquireLock();
        var memories = LoadLocked();
        memories.Add(fact);
        SaveLocked(memories);
    }

    public int Forget(string query)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        using var fileLock = AcquireLock();
        var memories = LoadLocked();
        int removed;
        if (query.All(char.IsAsciiDigit))
        {
            if (!int.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index < 1 || index > memories.Count) return 0;
            memories.RemoveAt(index - 1);
            removed = 1;
        }
        else
        {
            removed = memories.RemoveAll(memory => memory.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        if (removed > 0) SaveLocked(memories);
        return removed;
    }

    public bool ForgetSelected(int number, string expected)
    {
        using var fileLock = AcquireLock();
        var memories = LoadLocked();
        if (number < 1 || number > memories.Count || memories[number - 1] != expected) return false;
        memories.RemoveAt(number - 1);
        SaveLocked(memories);
        return true;
    }

    private List<string> LoadLocked()
    {
        if (!File.Exists(path))
        {
            var empty = new List<string>();
            SaveLocked(empty);
            return empty;
        }
        var memories = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("The memory file must contain a JSON array.");
        if (memories.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("The memory file contains an empty or invalid entry.");
        return memories;
    }

    private void SaveLocked(List<string> memories)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(stream, memories, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private FileStream AcquireLock()
    {
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path + ".lock", options);
    }
}
