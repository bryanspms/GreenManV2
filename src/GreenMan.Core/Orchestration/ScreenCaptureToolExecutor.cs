using System.Text.Json;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;

namespace GreenMan.Core.Orchestration;

public sealed class ScreenCaptureToolExecutor(IScreenCapture capture) : IAssistantToolExecutor
{
    public IReadOnlyList<ToolSpec> Tools { get; } =
    [
        new("capture_screen", "Capture the screen for visual analysis after explicit user approval.",
            """{"type":"object","properties":{},"additionalProperties":false}""")
    ];

    public Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (call.Name != "capture_screen") throw new InvalidOperationException($"Unknown tool '{call.Name}'.");
        if (call.ArgumentsJson.Length > 8192) throw new InvalidDataException("Screen capture arguments exceed the size limit.");
        using var document = JsonDocument.Parse(call.ArgumentsJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Any())
            throw new InvalidDataException("capture_screen does not accept arguments.");
        return Task.FromResult(new PreparedToolAction(
            new ToolApproval(call.Name,
                "Capture the desktop screen. The image may contain sensitive information and cannot be redacted. " +
                "It will be sent to the selected model; the image itself is not recorded.", null),
            true,
            async token => new ToolExecutionResult("Screen captured; the image is attached for analysis.",
                await capture.CaptureAsync(token).ConfigureAwait(false))));
    }
}
