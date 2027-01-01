namespace GreenMan.Core.Models;

public sealed class AvatarIdleAnimation
{
    private TimeSpan _lastActivity;

    public float Progress { get; private set; }

    public void RecordActivity(TimeSpan now) => _lastActivity = now;

    public void Update(TimeSpan now, TimeSpan elapsed, AvatarState state, TimeSpan idleDelay)
    {
        if (state != AvatarState.Idle) RecordActivity(now);
        var resting = state == AvatarState.Idle && now - _lastActivity >= idleDelay;
        var seconds = Math.Max(0, elapsed.TotalSeconds);
        var change = (float)(seconds / (resting ? 3.0 : 1.2));
        Progress = Math.Clamp(Progress + (resting ? change : -change), 0, 1);
    }
}
