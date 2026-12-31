using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using Xunit;

namespace GreenMan.Core.Tests;

public class ToolExecutionTests
{
    [Theory]
    [InlineData(PermissionMode.Strict, true)]
    [InlineData(PermissionMode.WorkspaceAuto, false)]
    public async Task WorkspacePolicyAndDiffAreEnforced(PermissionMode mode, bool requiresApproval)
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "file");
        try
        {
            await File.WriteAllTextAsync(path, "old\nvalue");
            var executor = new FileSystemToolExecutor(new SafeLocalFileSystem(), directory, mode);
            var read = await Prepare(executor, "read_file", new { path = "file" });
            Assert.False(read.RequiresApproval);
            Assert.Equal("old\nvalue", (await read.ExecuteAsync(default)).Text);
            var action = await Prepare(executor, "patch_file", new { path = "file", old_text = "value", new_text = "new" });
            Assert.Equal(requiresApproval, action.RequiresApproval);
            Assert.NotNull(action.Preview.Diff);
            await AssertValidDiffAsync(directory, action.Preview.Diff);
            Assert.Equal("old\nvalue", await File.ReadAllTextAsync(path));
            Assert.Equal("File updated.", (await action.ExecuteAsync(default)).Text);
            Assert.Equal("old\nnew", await File.ReadAllTextAsync(path));
            var deletion = await Prepare(executor, "delete_file", new { path = "file" });
            Assert.True(deletion.RequiresApproval);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task RejectedWritesNeverRunAndChangedFilesAreNotOverwritten()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "file");
        try
        {
            await File.WriteAllTextAsync(path, "original");
            var executor = new FileSystemToolExecutor(new SafeLocalFileSystem(), directory, PermissionMode.Strict);
            var router = new ProviderRouter();
            router.Register(ProviderKind.Local, new WriteProvider());
            var result = await new AssistantOrchestrator(router, executor).RunAsync(
                new LlmRequest("local:test", []), (_, _) => Task.FromResult(false));
            Assert.Equal("finished", result);
            Assert.Equal("original", await File.ReadAllTextAsync(path));

            var action = await Prepare(executor, "write_file", new { path = "file", content = "new" });
            await File.WriteAllTextAsync(path, "changed");
            await Assert.ThrowsAsync<IOException>(() => action.ExecuteAsync(default));
            Assert.Equal("changed", await File.ReadAllTextAsync(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task OutsideMutationsRequireAccessApprovalBeforeDiffAndAnotherApprovalToWrite()
    {
        var directory = NewDirectory();
        var workspace = Path.Combine(directory, "workspace");
        Directory.CreateDirectory(workspace);
        var outside = Path.Combine(directory, "outside.txt");
        try
        {
            await File.WriteAllTextAsync(outside, "old");
            var executor = new FileSystemToolExecutor(new SafeLocalFileSystem(), workspace, PermissionMode.WorkspaceAuto);
            var read = await Prepare(executor, "read_file", new { path = outside });
            Assert.True(read.RequiresApproval);
            var first = await Prepare(executor, "write_file", new { path = outside, content = "new" });
            Assert.True(first.RequiresApproval);
            Assert.Null(first.Preview.Diff);
            Assert.NotNull(first.AfterApproval);
            var second = await first.AfterApproval(default);
            Assert.True(second.RequiresApproval);
            Assert.Contains("-old", second.Preview.Diff);
            Assert.Equal("old", await File.ReadAllTextAsync(outside));
            await second.ExecuteAsync(default);
            Assert.Equal("new", await File.ReadAllTextAsync(outside));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RejectingEitherOutsideApprovalDoesNotModifyOrRecord(int rejectAt)
    {
        var directory = NewDirectory();
        var workspace = Path.Combine(directory, "workspace");
        Directory.CreateDirectory(workspace);
        var outside = Path.Combine(directory, "outside.txt");
        try
        {
            await File.WriteAllTextAsync(outside, "old");
            var provider = new WriteProvider(outside);
            var router = new ProviderRouter();
            router.Register(ProviderKind.Local, provider);
            var executor = new FileSystemToolExecutor(new SafeLocalFileSystem(), workspace, PermissionMode.WorkspaceAuto);
            var approvals = new List<ToolApproval>();
            var recordings = 0;
            await new AssistantOrchestrator(router, executor).RunAsync(new LlmRequest("local:test", []),
                (preview, _) => { approvals.Add(preview); return Task.FromResult(approvals.Count != rejectAt); },
                recordApproved: (_, _, _, _, _) => { recordings++; return Task.CompletedTask; });

            Assert.Equal(rejectAt, approvals.Count);
            Assert.Null(approvals[0].Diff);
            if (rejectAt == 2) Assert.Contains("-old", approvals[1].Diff);
            Assert.Equal("old", await File.ReadAllTextAsync(outside));
            Assert.Equal(0, recordings);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task SearchSkipsLinksAndFindsNestedText()
    {
        var directory = NewDirectory();
        var nested = Path.Combine(directory, "nested");
        Directory.CreateDirectory(nested);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(nested, "notes.txt"), "one\nneedle here\n");
            await File.WriteAllBytesAsync(Path.Combine(nested, "binary"), [0xff, 0xfe, 0xff]);
            if (OperatingSystem.IsLinux()) Directory.CreateSymbolicLink(Path.Combine(directory, "linked"), nested);
            var executor = new FileSystemToolExecutor(new SafeLocalFileSystem(), directory, PermissionMode.Strict);
            var action = await Prepare(executor, "search_files", new { path = ".", query = "needle" });
            Assert.False(action.RequiresApproval);
            using var json = JsonDocument.Parse((await action.ExecuteAsync(default)).Text);
            var match = Assert.Single(json.RootElement.GetProperty("matches").EnumerateArray());
            Assert.Equal(2, match.GetProperty("line").GetInt32());
            Assert.True(json.RootElement.GetProperty("skipped").GetInt32() >= 1);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task EmptyNewFileHasValidDiff()
    {
        var directory = NewDirectory();
        try
        {
            var executor = new FileSystemToolExecutor(new SafeLocalFileSystem(), directory, PermissionMode.Strict);
            var action = await Prepare(executor, "write_file", new { path = "file", content = "" });
            Assert.True(action.RequiresApproval);
            await AssertValidDiffAsync(directory, action.Preview.Diff!);
            await action.ExecuteAsync(default);
            Assert.True(File.Exists(Path.Combine(directory, "file")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("", "a\n")]
    [InlineData("a\n", "")]
    [InlineData("a", "a\n")]
    [InlineData("a\r\nb\r\n", "a\r\nc\r\n")]
    public async Task DiffAppliesForEmptyAndNewlineChanges(string before, string after)
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "file");
            await File.WriteAllTextAsync(path, before);
            var diff = UnifiedDiff.Create(before, after);
            await AssertValidDiffAsync(directory, diff);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string NewDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "greenman-tools-" + Guid.NewGuid());
        Directory.CreateDirectory(path);
        return path;
    }

    private static Task<PreparedToolAction> Prepare(FileSystemToolExecutor executor, string name, object arguments) =>
        executor.PrepareAsync(new ToolCall("1", name, JsonSerializer.Serialize(arguments)), default);

    private static async Task AssertValidDiffAsync(string directory, string diff)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        info.ArgumentList.Add("apply");
        info.ArgumentList.Add("--check");
        info.ArgumentList.Add("-");
        using var process = Process.Start(info)!;
        await process.StandardInput.WriteAsync(diff);
        process.StandardInput.Close();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
    }

    private sealed class WriteProvider(string path = "file") : ILlmProvider
    {
        private int _calls;
        public ProviderKind Kind => ProviderKind.Local;
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ToolCallCompletion> CompleteWithToolsAsync(LlmRequest request, IReadOnlyList<ToolSpec>? tools = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_calls++ == 0
                ? new ToolCallCompletion(null, [new ToolCall("1", "write_file", JsonSerializer.Serialize(new { path, content = "new" }))], "test", TimeSpan.Zero)
                : new ToolCallCompletion("finished", [], "test", TimeSpan.Zero));
    }
}
