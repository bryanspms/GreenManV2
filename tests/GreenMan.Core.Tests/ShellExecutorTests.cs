using GreenMan.Core.Orchestration;
using Xunit;

namespace GreenMan.Core.Tests;

public class ShellExecutorTests
{
    [Fact]
    public async Task CapturesBothStreamsAndExitCode()
    {
        var command = OperatingSystem.IsWindows()
            ? "echo output & echo error 1>&2 & exit /b 7"
            : "printf output; printf error >&2; exit 7";
        var result = await new ShellExecutor().ExecuteAsync(command);

        Assert.Equal(7, result.ExitCode);
        Assert.Contains("output", result.StandardOutput);
        Assert.Contains("error", result.StandardError);
        Assert.False(result.StandardOutputTruncated);
        Assert.False(result.StandardErrorTruncated);
    }

    [Fact]
    public async Task TruncatesOutputWithoutBlockingTheCommand()
    {
        if (!OperatingSystem.IsLinux()) return;

        var result = await new ShellExecutor().ExecuteAsync("yes x | head -c 100000");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(ShellExecutor.MaxOutputCharacters, result.StandardOutput.Length);
        Assert.True(result.StandardOutputTruncated);
    }

    [Fact]
    public async Task TimesOutAndHonorsCancellation()
    {
        if (!OperatingSystem.IsLinux()) return;

        var executor = new ShellExecutor();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            executor.ExecuteAsync("sleep 10", timeout: TimeSpan.FromMilliseconds(100)));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            executor.ExecuteAsync("sleep 10", cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task RejectsInvalidTimeout()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new ShellExecutor().ExecuteAsync("echo ok", timeout: TimeSpan.Zero));
    }
}
