using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.SpellChecker;
using Avalonia.VisualTree;

namespace GreenMan.Desktop.Controls;

internal static class PromptSpellCheck
{
    public static void Initialize(TextBox input, Action<string> reportError)
    {
        var config = SpellCheckerConfig.Create("en_US");
        SpellChecker checker;
        try
        {
            checker = new SpellChecker(config);
            checker.CheckSpellingFullText("test");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            reportError(ex.Message);
            return;
        }

        input.Styles.Add(new StyleInclude(new Uri("avares://Avalonia.SpellChecker/"))
        {
            Source = new Uri("avares://Avalonia.SpellChecker/Styles/SpellCheckerStyles.axaml")
        });
        input.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<SpellCheckerTextPresenter>("PART_TextPresenter") is { } presenter)
                presenter.SpellChecker = checker;
            else
                reportError("The input control could not initialize its spell-check presenter.");
        };
        input.AddHandler(Control.ContextRequestedEvent, (_, e) =>
        {
            if (input.ContextFlyout is not MenuFlyout menu ||
                input.GetVisualDescendants().OfType<SpellCheckerTextPresenter>().FirstOrDefault() is not { } presenter)
                return;

            var text = input.Text ?? "";
            var hasPointer = e.TryGetPosition(presenter, out var point);
            var position = hasPointer ? presenter.TextLayout.HitTestPoint(point).TextPosition : input.CaretIndex;
            var word = checker.CheckSpellingFullText(text)
                .FirstOrDefault(w => w.Start <= position &&
                    (position < w.Start + w.Length || (!hasPointer && position == w.Start + w.Length)));
            if (word is null) return;

            var suggestions = checker.GetSuggestions(word.Word, word.Start, word.Length).Take(8).ToArray();
            if (suggestions.Length == 0) return;
            var added = new List<object>();
            foreach (var suggestion in suggestions)
            {
                var item = new MenuItem { Header = suggestion.WordSuggested };
                item.Click += (_, _) =>
                {
                    if (input.Text != text) return;
                    input.SetCurrentValue(TextBox.TextProperty,
                        text.Remove(word.Start, word.Length).Insert(word.Start, suggestion.WordSuggested));
                    input.CaretIndex = word.Start + suggestion.WordSuggested.Length;
                };
                added.Add(item);
            }
            added.Add(new Separator());
            for (var i = 0; i < added.Count; i++) menu.Items.Insert(i, added[i]);
            void Cleanup(object? sender, EventArgs args)
            {
                menu.Closed -= Cleanup;
                foreach (var item in added) menu.Items.Remove(item);
            }
            menu.Closed += Cleanup;
        }, RoutingStrategies.Tunnel);
    }
}
