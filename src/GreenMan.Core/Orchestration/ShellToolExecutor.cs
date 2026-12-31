using System.Text.Json;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Security;

namespace GreenMan.Core.Orchestration;

/// <summary>Prepares shell commands for explicit user approval.</summary>
public sealed class ShellToolExecutor(IShellExecutor shell, string? workspace) : IAssistantToolExecutor
{
    public IReadOnlyList<ToolSpec> Tools { get; } =
    [
        new ToolSpec("run_shell_command", "Run a shell command after user approval. Each call starts a fresh shell; environment and directory changes do not persist between calls.",
            """
            {"type":"object","properties":{"command":{"type":"string"},"working_dir":{"type":"string"},"timeout_sec":{"type":"integer","minimum":1,"maximum":120}},"required":["command"],"additionalProperties":false}
            """)
    ];

    public Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (call.Name != "run_shell_command")
            throw new InvalidOperationException($"Unknown tool '{call.Name}'.");
        if (call.ArgumentsJson.Length > 65536)
            throw new InvalidDataException("Tool arguments exceed the 65536-character limit.");

        using var document = JsonDocument.Parse(call.ArgumentsJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Tool arguments must be a JSON object.");
        foreach (var property in root.EnumerateObject())
            if (property.Name is not ("command" or "working_dir" or "timeout_sec"))
                throw new InvalidDataException($"Unknown shell argument '{property.Name}'.");
        if (!root.TryGetProperty("command", out var commandValue) || commandValue.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(commandValue.GetString()))
            throw new InvalidDataException("A nonempty shell command is required.");
        var command = commandValue.GetString()!;
        var directory = workspace;
        if (root.TryGetProperty("working_dir", out var directoryValue))
        {
            if (directoryValue.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(directoryValue.GetString()))
                throw new InvalidDataException("The working directory must be a nonempty string.");
            var value = directoryValue.GetString()!;
            if (Path.IsPathFullyQualified(value))
                directory = Path.GetFullPath(value);
            else if (!string.IsNullOrEmpty(workspace))
                directory = Path.GetFullPath(value, Path.GetFullPath(workspace));
            else
                throw new InvalidDataException("Select a workspace or supply an absolute working directory.");
        }
        if (string.IsNullOrEmpty(directory))
            throw new InvalidDataException("Select a workspace or supply an absolute working directory.");
        directory = Path.GetFullPath(directory);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Working directory not found: {directory}");

        var seconds = 30;
        if (root.TryGetProperty("timeout_sec", out var timeoutValue) &&
            (timeoutValue.ValueKind != JsonValueKind.Number || !timeoutValue.TryGetInt32(out seconds) || seconds is < 1 or > 120))
            throw new InvalidDataException("Timeout must be an integer between 1 and 120 seconds.");

        var preview = $"Command: {JsonSerializer.Serialize(command)}\nWorking directory: {JsonSerializer.Serialize(directory)}\nTimeout: {seconds} seconds";
        var approvedDirectory = directory;
        return Task.FromResult(new PreparedToolAction(new ToolApproval(call.Name, preview, null), true,
            async token =>
            {
                var result = await shell.ExecuteAsync(command, approvedDirectory, TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);
                return $"Exit code: {result.ExitCode}\nStandard output{(result.StandardOutputTruncated ? " (truncated)" : "")}:\n{PiiScrubber.Scrub(result.StandardOutput)}" +
                       $"\nStandard error{(result.StandardErrorTruncated ? " (truncated)" : "")}:\n{PiiScrubber.Scrub(result.StandardError)}";
            }));
    }
}
