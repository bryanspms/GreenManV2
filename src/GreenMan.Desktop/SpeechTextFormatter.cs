using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GreenMan.Desktop;

internal static partial class SpeechTextFormatter
{
    public static string Format(string text)
    {
        text = MarkdownLink().Replace(text, "$1");
        text = HeadingOrQuote().Replace(text, "");
        text = EmphasisUnderscore().Replace(text, "");
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '*' or '`' or '~') continue;
            if (rune.Value is '|' or '\t')
            {
                result.Append(' ');
                continue;
            }
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.OtherSymbol)
            {
                if (rune.Value is '\r' or '\n') result.Append(' ');
                continue;
            }
            result.Append(rune);
        }
        return RepeatedSpaces().Replace(result.ToString(), " ").Trim();
    }

    [GeneratedRegex(@"!?\[([^\]\r\n]+)\]\([^\)\r\n]+\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"(?m)^[ \t]{0,3}(?:#{1,6}[ \t]+|>[ \t]*|[-+][ \t]+)")]
    private static partial Regex HeadingOrQuote();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])_+|_+(?![\p{L}\p{N}])")]
    private static partial Regex EmphasisUnderscore();

    [GeneratedRegex(@" {2,}")]
    private static partial Regex RepeatedSpaces();
}
