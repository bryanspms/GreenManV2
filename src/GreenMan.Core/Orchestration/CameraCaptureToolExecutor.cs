using System.Text.Json;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;

namespace GreenMan.Core.Orchestration;

/// <summary>Approval is needed only while video is off; turning video on is the user's consent.</summary>
public sealed class CameraCaptureToolExecutor(Func<bool> isVideoActive,
    Func<CancellationToken, Task<ChatImage>> capture) : IAssistantToolExecutor
{
    public const string ToolName = "capture_camera_frame";

    public IReadOnlyList<ToolSpec> Tools { get; } =
    [
        new(ToolName, "See through the user's webcam: capture one still frame of the physical surroundings " +
            "(the user, objects they hold, the room). Opens the camera if needed.",
            """{"type":"object","properties":{},"additionalProperties":false}""")
    ];

    public Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (call.Name != ToolName) throw new InvalidOperationException($"Unknown tool '{call.Name}'.");
        if (call.ArgumentsJson.Length > 8192) throw new InvalidDataException("Camera capture arguments exceed the size limit.");
        using var document = JsonDocument.Parse(call.ArgumentsJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Any())
            throw new InvalidDataException($"{ToolName} does not accept arguments.");
        return Task.FromResult(new PreparedToolAction(
            new ToolApproval(call.Name,
                "Turn on the camera and capture a picture. The camera stays on until you turn Video off. " +
                "The picture will be sent to the selected model; the image itself is not recorded.", null),
            !isVideoActive(),
            async token =>
            {
                var image = await capture(token).ConfigureAwait(false);
                return new ToolExecutionResult("Camera frame captured; the image is attached for analysis.", image);
            }));
    }
}
