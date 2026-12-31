namespace GreenMan.Core.Models;

public enum AvatarState
{
    Idle,
    Listening,
    Thinking,
    Speaking
}

public readonly record struct AvatarLipSyncFrame(float JawOpen, float MouthFunnel, float Energy);
