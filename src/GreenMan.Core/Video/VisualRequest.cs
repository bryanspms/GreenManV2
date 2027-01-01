using System.Text.RegularExpressions;

namespace GreenMan.Core.Video;

/// <summary>
/// Recognizes prompts that ask Green Man to use his eyes. Deliberately narrow: a match turns the camera on,
/// so requests such as "look at this code" must not match.
/// </summary>
public static partial class VisualRequest
{
    public static bool IsMatch(string prompt) => prompt.Length <= 300 && Pattern().IsMatch(prompt.Trim());

    [GeneratedRegex("""
        \bwhat\s+am\s+i\s+(holding|wearing|showing\s+you)\b
        | \b(describe|tell\s+me)\s+what\s+you(\s+can)?\s+see(?=\s*([.!?]|$)|\s+(now|here|in\s+front))
        | \bwhat\s+(do|can)\s+you\s+see(?=\s*([.!?]|$)|\s+(now|here|in\s+front|through))
        | \b(can|do)\s+you\s+see\s+(me|what\s+i('m|\s+am)\s+(holding|showing))\b
        | \blook\s+at\s+(me|this|what\s+i('m|\s+am)\s+(holding|showing))
              (?=\s*([.!?]|$)|\s+(thing|object|item|in\s+my\s+hand|i('m|\s+am)\s+holding))
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
