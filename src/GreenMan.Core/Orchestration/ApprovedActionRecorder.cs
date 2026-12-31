using System.Text;
using System.Text.Json;
using GreenMan.Core.Models;
using GreenMan.Core.Security;

namespace GreenMan.Core.Orchestration;

public sealed class ApprovedActionRecorder(string path)
{
    private readonly SemaphoreSlim _mutex = new(1, 1);

    public async Task AppendAsync(
        string sequenceId, int step, string model, ToolCall call, ToolApproval approval, string result,
        CancellationToken cancellationToken = default)
    {
        var record = new
        {
            sequenceId,
            step,
            timestamp = DateTimeOffset.UtcNow,
            model = PiiScrubber.Scrub(model),
            tool = PiiScrubber.Scrub(call.Name),
            arguments = PiiScrubber.Scrub(call.ArgumentsJson),
            target = PiiScrubber.Scrub(approval.Target),
            diff = approval.Diff is null ? null : PiiScrubber.Scrub(approval.Diff),
            result = PiiScrubber.Scrub(result)
        };
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record) + "\n");
        await _mutex.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (new FileInfo(path).LinkTarget is not null)
                throw new IOException("The dataset path cannot be a symbolic link.");
            if (!OperatingSystem.IsWindows() && File.Exists(path))
            {
                var mode = File.GetUnixFileMode(path);
                const UnixFileMode otherAccess = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                                                   UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
                if ((mode & otherAccess) != 0)
                    throw new UnauthorizedAccessException("The existing dataset must not be accessible to group or other users.");
            }
            var options = new FileStreamOptions
            {
                Mode = FileMode.Append,
                Access = FileAccess.Write,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var file = new FileStream(path, options);
            await file.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _mutex.Release();
        }
    }
}
