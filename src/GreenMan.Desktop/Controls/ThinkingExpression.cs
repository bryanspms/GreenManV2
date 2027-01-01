using System;

namespace GreenMan.Desktop.Controls;

/// <summary>
/// Random eye darts and eyebrow movements while the avatar is thinking.
/// </summary>
public sealed class ThinkingExpression(Random random)
{
    private double _glanceTarget, _glanceRemaining, _leftTarget, _rightTarget, _browRemaining;
    private int _side = 1;

    /// <summary>Side-to-side pupil offset, from -1 to 1.</summary>
    public float Glance { get; private set; }

    /// <summary>Screen-left eyebrow, from -1 (scrunched) through 0 (relaxed) to 1 (raised).</summary>
    public float LeftBrow { get; private set; }

    /// <summary>Screen-right eyebrow, on the same scale as <see cref="LeftBrow"/>.</summary>
    public float RightBrow { get; private set; }

    public void Update(TimeSpan elapsed, bool thinking)
    {
        var dt = elapsed.TotalSeconds;
        if (!thinking)
        {
            _glanceTarget = _leftTarget = _rightTarget = 0;
            // Let the eyes finish rising before the first movement.
            _glanceRemaining = 0.35;
            _browRemaining = 0.5;
        }
        else
        {
            if ((_glanceRemaining -= dt) <= 0)
            {
                _side = -_side;
                _glanceTarget = _side * (0.35 + 0.65 * random.NextDouble());
                _glanceRemaining = 0.25 + 0.95 * random.NextDouble();
            }
            if ((_browRemaining -= dt) <= 0) MoveBrows();
        }
        Glance += (float)((_glanceTarget - Glance) * (1 - Math.Exp(-dt * 18)));
        var browStep = 1 - Math.Exp(-dt * 9);
        LeftBrow += (float)((_leftTarget - LeftBrow) * browStep);
        RightBrow += (float)((_rightTarget - RightBrow) * browStep);
    }

    private void MoveBrows()
    {
        if (_leftTarget != 0 || _rightTarget != 0)
        {
            _leftTarget = _rightTarget = 0;
            _browRemaining = 0.4 + 1.4 * random.NextDouble();
            return;
        }

        var amount = 0.7 + 0.3 * random.NextDouble();
        if (random.NextDouble() < 0.6)
        {
            // Only one eyebrow is ever raised at a time.
            if (random.Next(2) == 0) _leftTarget = amount;
            else _rightTarget = amount;
            _browRemaining = 1.2 + 1.6 * random.NextDouble();
        }
        else
        {
            var which = random.Next(3); // left, right, or both
            if (which != 1) _leftTarget = -amount;
            if (which != 0) _rightTarget = -amount;
            _browRemaining = 0.5 + 1.0 * random.NextDouble();
        }
    }
}
