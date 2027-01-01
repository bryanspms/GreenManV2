using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using GreenMan.Core.Video;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class CameraVisionTests
{
    [Theory]
    [InlineData("What am I holding?", true)]
    [InlineData("Describe what you see", true)]
    [InlineData("Look at this.", true)]
    [InlineData("Can you see me?", true)]
    [InlineData("Look at this code and fix it", false)]
    [InlineData("What do you see in this log file?", false)]
    public void OnlyRequestsAboutTheSurroundingsTurnTheCameraOn(string prompt, bool expected) =>
        Assert.Equal(expected, VisualRequest.IsMatch(prompt));

    [Fact]
    public void JpegFramesAreSplitAcrossReadBoundaries()
    {
        var splitter = new JpegStreamSplitter();
        var frames = new List<byte[]>();
        byte[] stream = [0xFF, 0xD8, 1, 0xFF, 0xD9, 0xFF, 0xD8, 2, 0xFF, 0xD9];
        foreach (var value in stream) splitter.Add([value], frames.Add);
        Assert.Equal([stream[..5], stream[5..]], frames);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CameraToolNeedsApprovalOnlyWhileVideoIsOff(bool videoActive)
    {
        var tool = new CameraCaptureToolExecutor(() => videoActive,
            _ => Task.FromResult(new ChatImage("image/jpeg", "AA==")));
        var action = await tool.PrepareAsync(new ToolCall("1", "capture_camera_frame", "{}"), default);
        Assert.Equal(!videoActive, action.RequiresApproval);
        Assert.Equal("image/jpeg", (await action.ExecuteAsync(default)).Image!.MediaType);
    }
}
