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
        float left = 0, right = 0, scrunched = 0, relaxed = 1;
        for (var i = 0; i < 300; i++)
        {
            expression.Update(frame, true);
            left = Math.Min(left, expression.Glance);
            right = Math.Max(right, expression.Glance);
            scrunched = Math.Max(scrunched, expression.Furrow);
            // Only sample relaxation after the first scrunch.
            if (scrunched > 0.5f) relaxed = Math.Min(relaxed, expression.Furrow);
        }
        Assert.InRange(left, -1, -0.3f);
        Assert.InRange(right, 0.3f, 1);
        Assert.InRange(scrunched, 0.5f, 1);
        Assert.InRange(relaxed, 0, 0.1f);

        for (var i = 0; i < 40; i++) expression.Update(frame, false);
        Assert.InRange(expression.Glance, -0.001f, 0.001f);
        Assert.InRange(expression.Furrow, 0, 0.001f);
    }
}
