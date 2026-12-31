using System.Text.Json;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Security;

namespace GreenMan.Core.Orchestration;

public sealed class WindowToolExecutor(IWindowManager windows) : IAssistantToolExecutor
{
    public IReadOnlyList<ToolSpec> Tools { get; } =
    [
        new ToolSpec("list_windows", "List visible desktop windows.", """{"type":"object","properties":{},"additionalProperties":false}"""),
        new ToolSpec("get_active_window", "Get the focused desktop window.", """{"type":"object","properties":{},"additionalProperties":false}"""),
        new ToolSpec("focus_window", "Focus a window after approval.", """{"type":"object","properties":{"window_id":{"type":"string"}},"required":["window_id"],"additionalProperties":false}"""),
        new ToolSpec("move_window", "Move and resize a window after approval.", """{"type":"object","properties":{"window_id":{"type":"string"},"x":{"type":"integer"},"y":{"type":"integer"},"width":{"type":"integer","minimum":1,"maximum":32768},"height":{"type":"integer","minimum":1,"maximum":32768}},"required":["window_id","x","y","width","height"],"additionalProperties":false}"""),
        new ToolSpec("close_window", "Request a window to close after approval.", """{"type":"object","properties":{"window_id":{"type":"string"}},"required":["window_id"],"additionalProperties":false}""")
    ];

    public async Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (call.ArgumentsJson.Length > 8192) throw new InvalidDataException("Window tool arguments exceed the size limit.");
        using var document = JsonDocument.Parse(call.ArgumentsJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Tool arguments must be a JSON object.");
        if (call.Name is "list_windows" or "get_active_window")
        {
            EnsureFields(root);
            return new PreparedToolAction(new ToolApproval(call.Name, "Desktop windows", null), false,
                async token =>
                {
                    var list = await windows.ListWindowsAsync(token).ConfigureAwait(false);
                    var selected = call.Name == "get_active_window" ? list.Where(item => item.IsFocused) : list;
                    return JsonSerializer.Serialize(selected.Select(item => item with
                    {
                        Title = PiiScrubber.Scrub(item.Title),
                        AppName = PiiScrubber.Scrub(item.AppName)
                    }));
                });
        }

        if (call.Name is not ("focus_window" or "move_window" or "close_window"))
            throw new InvalidOperationException($"Unknown tool '{call.Name}'.");
        EnsureFields(root, call.Name == "move_window" ? ["window_id", "x", "y", "width", "height"] : ["window_id"]);
        if (!root.TryGetProperty("window_id", out var idValue) || idValue.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(idValue.GetString()))
            throw new InvalidDataException("A window_id is required.");
        var id = idValue.GetString()!;
        var x = 0; var y = 0; var width = 0; var height = 0;
        if (call.Name == "move_window")
        {
            x = GetInteger(root, "x"); y = GetInteger(root, "y");
            width = GetInteger(root, "width"); height = GetInteger(root, "height");
            if (width is < 1 or > 32768 || height is < 1 or > 32768)
                throw new InvalidDataException("Window dimensions must be between 1 and 32768.");
        }
        var target = (await windows.ListWindowsAsync(cancellationToken).ConfigureAwait(false))
            .SingleOrDefault(window => window.Id == id)
            ?? throw new InvalidDataException($"Window '{id}' is no longer available.");
        var preview = $"Window ID: {JsonSerializer.Serialize(target.Id)}\nTitle: {JsonSerializer.Serialize(target.Title)}" +
                      $"\nApplication: {JsonSerializer.Serialize(target.AppName)}\nProcess ID: {target.ProcessId?.ToString() ?? "unknown"}" +
                      (call.Name == "move_window" ? $"\nPosition: {x}, {y}\nSize: {width} x {height}" : "");
        return new PreparedToolAction(new ToolApproval(call.Name, preview, null), true,
            async token =>
            {
                var current = (await windows.ListWindowsAsync(token).ConfigureAwait(false))
                    .SingleOrDefault(window => window.Id == id);
                if (current is null || current.Title != target.Title || current.AppName != target.AppName || current.ProcessId != target.ProcessId)
                    throw new InvalidOperationException("The selected window changed after approval; no action was taken.");
                var accepted = call.Name switch
                {
                    "focus_window" => await windows.FocusWindowAsync(id, token).ConfigureAwait(false),
                    "move_window" => await windows.MoveWindowAsync(id, x, y, width, height, token).ConfigureAwait(false),
                    _ => await windows.CloseWindowAsync(id, token).ConfigureAwait(false)
                };
                return accepted ? "Window action requested." : "The operating system did not accept the window action.";
            });
    }

    private static void EnsureFields(JsonElement root, params string[] permitted)
    {
        foreach (var property in root.EnumerateObject())
            if (!permitted.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"Unknown window argument '{property.Name}'.");
    }

    private static int GetInteger(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
            throw new InvalidDataException($"{name} must be an integer.");
        return result;
    }
}
