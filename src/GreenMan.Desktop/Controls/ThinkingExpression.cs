using System;

namespace GreenMan.Desktop.Controls;

/// <summary>
/// Random eye darts and brow scrunches while the avatar is thinking.
/// </summary>
public sealed class ThinkingExpression(Random random)
{
    private double _glanceTarget, _glanceRemaining, _furrowTarget, _furrowRemaining;
    private int _side = 1;

    /// <summary>Side-to-side pupil offset, from -1 to 1.</summary>
    public float Glance { get; private set; }

    /// <summary>Brow scrunch, from 0 (relaxed) to 1.</summary>
    public float Furrow { get; private set; }

    public void Update(TimeSpan elapsed, bool thinking)
    {
        var dt = elapsed.TotalSeconds;
        if (!thinking)
        {
            _glanceTarget = _furrowTarget = 0;
            // Let the eyes finish rising before the first movement.
            _glanceRemaining = 0.35;
            _furrowRemaining = 0.5;
        }
        else
        {
            if ((_glanceRemaining -= dt) <= 0)
            {
                _side = -_side;
                _glanceTarget = _side * (0.35 + 0.65 * random.NextDouble());
                _glanceRemaining = 0.25 + 0.95 * random.NextDouble();
            }
            if ((_furrowRemaining -= dt) <= 0)
            {
                var scrunch = _furrowTarget == 0;
                _furrowTarget = scrunch ? 0.6 + 0.4 * random.NextDouble() : 0;
                _furrowRemaining = scrunch
                    ? 0.5 + 1.0 * random.NextDouble()
                    : 0.4 + 1.4 * random.NextDouble();
            }
        }
        Glance += (float)((_glanceTarget - Glance) * (1 - Math.Exp(-dt * 18)));
        Furrow += (float)((_furrowTarget - Furrow) * (1 - Math.Exp(-dt * 9)));
    }
}
