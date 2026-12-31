using GreenMan.Core.Models;

namespace GreenMan.Core.Audio;

/// <summary>Approximate mouth shapes for the SAPI visemes 0-21. Energy is synthesized from openness, not measured.</summary>
public static class SapiVisemeMapper
{
    private static readonly (float Jaw, float Funnel)[] Shapes =
    [
        (0f, 0f),                                                   // silence
        (.7f, 0f), (1f, 0f), (.8f, .5f), (.5f, 0f), (.4f, .3f),     // ae, aa, ao, eh, er
        (.25f, 0f), (.2f, 1f), (.5f, .8f), (.8f, .4f), (.7f, .6f),  // iy, uw, ow, aw, oy
        (.8f, 0f), (.35f, 0f), (.25f, .6f), (.35f, 0f), (.1f, 0f),  // ay, h, r, l, s
        (.2f, .7f), (.2f, 0f), (.1f, 0f), (.2f, 0f), (.3f, 0f),     // sh, th, f, t, k
        (0f, 0f)                                                    // p, b, m
    ];

    public static AvatarLipSyncFrame Map(int viseme)
    {
        if (viseme <= 0 || viseme >= Shapes.Length) return default;
        var (jaw, funnel) = Shapes[viseme];
        return jaw == 0 ? default : new AvatarLipSyncFrame(jaw, funnel, .3f + .7f * jaw);
    }
}
