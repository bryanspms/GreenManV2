using GreenMan.Desktop.Controls;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class ThinkingExpressionTests
{
    [Fact]
    public void MovesEyesAndBrowsWhileThinkingThenRelaxes()
    {
        var expression = new ThinkingExpression(new Random(1));
        var frame = TimeSpan.FromMilliseconds(33);
        float left = 0, right = 0;
        bool leftRaised = false, rightRaised = false, leftScrunched = false,
            rightScrunched = false, bothScrunched = false;
        for (var i = 0; i < 3000; i++)
        {
            expression.Update(frame, true);
            left = Math.Min(left, expression.Glance);
            right = Math.Max(right, expression.Glance);
            var (l, r) = (expression.LeftBrow, expression.RightBrow);
            Assert.False(l > 0.1f && r > 0.1f, "Both eyebrows were raised together.");
            leftRaised |= l > 0.5f && Math.Abs(r) < 0.1f;
            rightRaised |= r > 0.5f && Math.Abs(l) < 0.1f;
            leftScrunched |= l < -0.5f && Math.Abs(r) < 0.1f;
            rightScrunched |= r < -0.5f && Math.Abs(l) < 0.1f;
            bothScrunched |= l < -0.5f && r < -0.5f;
        }
        Assert.InRange(left, -1, -0.3f);
        Assert.InRange(right, 0.3f, 1);
        Assert.True(leftRaised && rightRaised && leftScrunched && rightScrunched && bothScrunched);

        for (var i = 0; i < 40; i++) expression.Update(frame, false);
        Assert.InRange(expression.Glance, -0.001f, 0.001f);
        Assert.InRange(expression.LeftBrow, -0.001f, 0.001f);
        Assert.InRange(expression.RightBrow, -0.001f, 0.001f);
    }
}
