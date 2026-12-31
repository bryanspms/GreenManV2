using System.Text.Json;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using Xunit;

namespace GreenMan.Core.Tests;

public class DatasetExportTests
{
    [Fact]
    public async Task RefusesToAppendThroughSymbolicLink()
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Path.Combine(Path.GetTempPath(), "greenman-dataset-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "target");
        var link = Path.Combine(directory, "dataset.jsonl");
        try
        {
            await File.WriteAllTextAsync(target, "unchanged");
            File.CreateSymbolicLink(link, target);
            var recorder = new ApprovedActionRecorder(link);
            var call = new ToolCall("1", "run_shell_command", "{}");
            await Assert.ThrowsAsync<IOException>(() =>
                recorder.AppendAsync("sequence", 1, "local:test", call, new ToolApproval(call.Name, "target", null), "done"));
            Assert.Equal("unchanged", await File.ReadAllTextAsync(target));
        }
        finally
        {
            File.Delete(link);
            File.Delete(target);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task RecordsSanitizedActionsAsSingleLineJson()
    {
        var directory = Path.Combine(Path.GetTempPath(), "greenman-dataset-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "dataset.jsonl");
        try
        {
            var recorder = new ApprovedActionRecorder(path);
            var call = new ToolCall("1", "run_shell_command", """{"command":"echo password=private-value"}""");
            var preview = new ToolApproval(call.Name, "password=private-value", null);
            await recorder.AppendAsync("sequence", 1, "local:test", call, preview, "person@example.com");
            await recorder.AppendAsync("sequence", 2, "local:test", call, preview, "done");

            var lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(2, lines.Length);
            Assert.DoesNotContain("private-value", string.Join("", lines));
            Assert.DoesNotContain("person@example.com", string.Join("", lines));
            using var first = JsonDocument.Parse(lines[0]);
            using var second = JsonDocument.Parse(lines[1]);
            Assert.Equal("sequence", first.RootElement.GetProperty("sequenceId").GetString());
            Assert.Equal(1, first.RootElement.GetProperty("step").GetInt32());
            Assert.Equal(2, second.RootElement.GetProperty("step").GetInt32());
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
