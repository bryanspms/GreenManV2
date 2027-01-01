using GreenMan.Core.Interfaces;

namespace GreenMan.Desktop;

public sealed record AvatarSubtitle(string Before, string Current, string After, bool IsApproximate);

internal sealed class SpeechSubtitlePages
{
    private const int PageLength = 96;
    private readonly string _text;
    private readonly List<(int Start, int End)> _pages = [];

    public SpeechSubtitlePages(string text)
    {
        _text = text;
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(start + PageLength, text.Length);
            if (end < text.Length)
            {
                var previousSpace = text.LastIndexOf(' ', end - 1, end - start);
                if (previousSpace > start) end = previousSpace;
            }
            _pages.Add((start, end));
            start = end;
            while (start < text.Length && text[start] == ' ') start++;
        }
    }

    public AvatarSubtitle First() => new(_text[_pages[0].Start.._pages[0].End], "", "", false);

    public AvatarSubtitle? At(SpeechWordProgress word)
    {
        if (word.Start < 0 || word.Length <= 0 || word.Start >= _text.Length ||
            word.Length > _text.Length - word.Start) return null;

        var low = 0;
        var high = _pages.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_pages[middle].Start <= word.Start) low = middle;
            else high = middle - 1;
        }
        var page = _pages[low];
        if (word.Start < page.Start || word.Start >= page.End) return null;
        var end = Math.Min(word.Start + word.Length, page.End);
        return new AvatarSubtitle(_text[page.Start..word.Start], _text[word.Start..end],
            _text[end..page.End], word.IsApproximate);
    }
}
