using System.Text;
using System.Text.Json;
using GreenMan.Core.Models;
using GreenMan.Core.Security;

namespace GreenMan.Core.Orchestration;

public sealed class FileSystemToolExecutor
    (SafeLocalFileSystem files, string? workspace, PermissionMode mode) : IAssistantToolExecutor
{
    private const int MaxArguments = 1024 * 1024;
    private readonly string? _workspace = string.IsNullOrWhiteSpace(workspace) ? null : Path.GetFullPath(workspace);

    public IReadOnlyList<ToolSpec> Tools { get; } =
    [
        new("read_file", "Read a UTF-8 text file.", """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"],"additionalProperties":false}"""),
        new("list_directory", "List a directory.", """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"],"additionalProperties":false}"""),
        new("search_files", "Search text files under a directory for literal text.", """{"type":"object","properties":{"path":{"type":"string"},"query":{"type":"string"}},"required":["path","query"],"additionalProperties":false}"""),
        new("write_file", "Replace or create a UTF-8 text file.", """{"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string"}},"required":["path","content"],"additionalProperties":false}"""),
        new("patch_file", "Replace one exact occurrence of old_text in a UTF-8 file.", """{"type":"object","properties":{"path":{"type":"string"},"old_text":{"type":"string"},"new_text":{"type":"string"}},"required":["path","old_text","new_text"],"additionalProperties":false}"""),
        new("delete_file", "Delete a file after approval.", """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"],"additionalProperties":false}""")
    ];

    public async Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (call.ArgumentsJson.Length > MaxArguments) throw new InvalidDataException("File tool arguments exceed the size limit.");
        using var document = JsonDocument.Parse(call.ArgumentsJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Tool arguments must be a JSON object.");
        string[] fields = call.Name switch
        {
            "read_file" or "list_directory" or "delete_file" => ["path"],
            "search_files" => ["path", "query"],
            "write_file" => ["path", "content"],
            "patch_file" => ["path", "old_text", "new_text"],
            _ => throw new InvalidOperationException($"Unknown tool '{call.Name}'.")
        };
        foreach (var property in root.EnumerateObject())
            if (!fields.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"Unknown file argument '{property.Name}'.");
        var path = ResolvePath(GetString(root, "path", false));
        var inside = IsInsideWorkspace(path);
        var target = $"Path: {JsonSerializer.Serialize(path)}";
        var content = call.Name == "write_file" ? GetString(root, "content", true) : null;
        var oldText = call.Name == "patch_file" ? GetString(root, "old_text", true) : null;
        var newText = call.Name == "patch_file" ? GetString(root, "new_text", true) : null;
        var query = call.Name == "search_files" ? GetString(root, "query", false) : null;

        if (call.Name is "read_file" or "list_directory" or "search_files")
        {
            return new PreparedToolAction(new ToolApproval(call.Name, target, null), !inside,
                async token => await ExecuteReadAsync(call.Name, path, query, token).ConfigureAwait(false));
        }

        if (!inside)
        {
            return new PreparedToolAction(
                new ToolApproval(call.Name, target + "\nAllow reading this outside-workspace file to prepare a preview.", null),
                true,
                _ => throw new InvalidOperationException("The file action has not been prepared."),
                token => PrepareMutationAsync(call.Name, path, target, false, content, oldText, newText, token));
        }
        return await PrepareMutationAsync(call.Name, path, target, true, content, oldText, newText, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PreparedToolAction> PrepareMutationAsync(string name, string path, string target, bool inside,
        string? content, string? oldText, string? newText, CancellationToken cancellationToken)
    {
        if (name == "delete_file")
        {
            var fingerprint = await files.FingerprintAsync(path, cancellationToken).ConfigureAwait(false);
            return new PreparedToolAction(new ToolApproval(name, $"{target}\nDelete file ({fingerprint.Length} bytes).", null), true,
                async token =>
                {
                    await files.DeleteIfUnchangedAsync(path, fingerprint, token).ConfigureAwait(false);
                    return "File deleted.";
                });
        }

        var before = await files.ReadOptionalAsync(path, cancellationToken).ConfigureAwait(false);
        string after;
        if (name == "write_file")
        {
            after = content!;
        }
        else
        {
            if (before is null) throw new FileNotFoundException("Cannot patch a missing file.", path);
            if (oldText!.Length == 0) throw new InvalidDataException("old_text cannot be empty.");
            var index = before.IndexOf(oldText!, StringComparison.Ordinal);
            if (index < 0 || before.IndexOf(oldText!, index + oldText!.Length, StringComparison.Ordinal) >= 0)
                throw new InvalidDataException("old_text must match exactly once.");
            after = before[..index] + newText + before[(index + oldText!.Length)..];
        }
        if (Encoding.UTF8.GetByteCount(after) > SafeLocalFileSystem.MaxFileBytes)
            throw new InvalidDataException("File exceeds the 256 KiB limit.");
        if (before == after)
            return new PreparedToolAction(new ToolApproval(name, target, null), false, _ => Task.FromResult<ToolExecutionResult>("File is unchanged."));
        var diff = UnifiedDiff.Create(before, after);
        return new PreparedToolAction(new ToolApproval(name, target, diff), !inside || mode != PermissionMode.WorkspaceAuto,
            async token =>
            {
                await files.WriteIfUnchangedAsync(path, before, after, token).ConfigureAwait(false);
                return "File updated.";
            });
    }

    private async Task<string> ExecuteReadAsync(string name, string path, string? query, CancellationToken cancellationToken)
    {
        if (name == "read_file")
            return PiiScrubber.Scrub(await files.ReadFileAsync(path, cancellationToken).ConfigureAwait(false));
        if (name == "list_directory")
            return JsonSerializer.Serialize((await files.ListDirectoryAsync(path, cancellationToken).ConfigureAwait(false)).Select(PiiScrubber.Scrub));
        return await SearchAsync(path, query!, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> SearchAsync(string root, string query, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        var matches = new List<object>();
        var directories = 0;
        var scannedFiles = 0;
        var bytes = 0;
        var skipped = 0;
        var truncated = false;
        pending.Push(root);
        while (pending.Count > 0 && !truncated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++directories > 200) { truncated = true; break; }
            var directory = pending.Pop();
            var entries = await files.ListEntriesAsync(directory, cancellationToken).ConfigureAwait(false);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsLink) { skipped++; continue; }
                var path = Path.Combine(directory, entry.Name);
                if (entry.IsDirectory) { pending.Push(path); continue; }
                if (++scannedFiles > 200) { truncated = true; break; }
                string text;
                try { text = await files.ReadFileAsync(path, cancellationToken).ConfigureAwait(false); }
                catch (InvalidDataException) { skipped++; continue; }
                bytes += Encoding.UTF8.GetByteCount(text);
                if (bytes > 4 * 1024 * 1024) { truncated = true; break; }
                var lines = text.Split('\n');
                for (var index = 0; index < lines.Length; index++)
                {
                    if (!lines[index].Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    var snippet = lines[index].Length > 512 ? lines[index][..512] + "..." : lines[index];
                    matches.Add(new { path = PiiScrubber.Scrub(path), line = index + 1, text = PiiScrubber.Scrub(snippet) });
                    if (matches.Count >= 50) { truncated = true; break; }
                }
                if (truncated) break;
            }
        }
        return JsonSerializer.Serialize(new { matches, truncated, skipped });
    }

    private string ResolvePath(string path)
    {
        if (Path.IsPathFullyQualified(path)) return Path.GetFullPath(path);
        if (_workspace is null) throw new InvalidDataException("Select a workspace or provide an absolute path.");
        return Path.GetFullPath(path, _workspace);
    }

    private bool IsInsideWorkspace(string path)
    {
        if (_workspace is null) return false;
        var relative = Path.GetRelativePath(_workspace, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !Path.IsPathRooted(relative);
    }

    private static string GetString(JsonElement root, string name, bool allowEmpty)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{name} must be a string.");
        var text = value.GetString()!;
        if (!allowEmpty && string.IsNullOrWhiteSpace(text)) throw new InvalidDataException($"{name} cannot be empty.");
        return text;
    }
}
