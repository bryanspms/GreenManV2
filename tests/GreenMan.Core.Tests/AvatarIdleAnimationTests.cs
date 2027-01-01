using GreenMan.Core.Models;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class AvatarIdleAnimationTests
{
    [Fact]
    public void WaitsForDelayThenReversesOnMouseActivity()
    {
        var animation = new AvatarIdleAnimation();
        var delay = TimeSpan.FromSeconds(60);
        animation.Update(TimeSpan.FromSeconds(59.9), TimeSpan.FromSeconds(1), AvatarState.Idle, delay);
        Assert.Equal(0, animation.Progress);
        animation.Update(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), AvatarState.Idle, delay);
        Assert.InRange(animation.Progress, 0.33f, 0.34f);
        animation.Update(TimeSpan.FromSeconds(62), TimeSpan.FromSeconds(2), AvatarState.Idle, delay);
        Assert.Equal(1, animation.Progress);
        animation.RecordActivity(TimeSpan.FromSeconds(62));
        animation.Update(TimeSpan.FromSeconds(62.6), TimeSpan.FromSeconds(0.6), AvatarState.Idle, delay);
        Assert.InRange(animation.Progress, 0.49f, 0.51f);
        animation.Update(TimeSpan.FromSeconds(63.2), TimeSpan.FromSeconds(0.6), AvatarState.Idle, delay);
        Assert.Equal(0, animation.Progress);
        animation.Update(TimeSpan.FromSeconds(121.9), TimeSpan.FromSeconds(1), AvatarState.Idle, delay);
        Assert.Equal(0, animation.Progress);
    }

    [Theory]
    [InlineData(AvatarState.Speaking)]
    [InlineData(AvatarState.Listening)]
    [InlineData(AvatarState.Thinking)]
    public void ActivityWakesAndRestartsIdleDelay(AvatarState state)
    {
        var animation = new AvatarIdleAnimation();
        var delay = TimeSpan.FromSeconds(1);
        animation.Update(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(3), AvatarState.Idle, delay);
        Assert.Equal(1, animation.Progress);
        animation.Update(TimeSpan.FromSeconds(4.6), TimeSpan.FromSeconds(0.6), state, delay);
        Assert.InRange(animation.Progress, 0.49f, 0.51f);
        animation.Update(TimeSpan.FromSeconds(5.2), TimeSpan.FromSeconds(0.6), state, delay);
        Assert.Equal(0, animation.Progress);
        animation.Update(TimeSpan.FromSeconds(6.1), TimeSpan.FromSeconds(0.9), AvatarState.Idle, delay);
        Assert.Equal(0, animation.Progress);
        animation.Update(TimeSpan.FromSeconds(6.3), TimeSpan.FromSeconds(0.2), AvatarState.Idle, delay);
        Assert.True(animation.Progress > 0);
    }
}
