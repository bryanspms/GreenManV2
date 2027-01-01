using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace GreenMan.Desktop.Controls;

internal sealed class PromptCommandSuggestions
{
    private sealed record Suggestion(string Text, string Value, int? MemoryNumber = null, string? Memory = null);

    private readonly TextBox _input;
    private readonly Popup _popup;
    private readonly Border _border;
    private readonly ListBox _list;
    private readonly MainViewModel _viewModel;
    private string? _dismissedText;

    public PromptCommandSuggestions(TextBox input, Popup popup, Border border, ListBox list, MainViewModel viewModel)
    {
        _input = input;
        _popup = popup;
        _border = border;
        _list = list;
        _viewModel = viewModel;
        _popup.PlacementTarget = _input;
        AutomationProperties.SetName(_list, "Slash command suggestions");
        _input.TextChanged += (_, _) => Refresh();
        _input.GotFocus += (_, _) => Refresh();
        _input.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!_input.IsKeyboardFocusWithin && !_list.IsKeyboardFocusWithin) _popup.IsOpen = false;
        }, DispatcherPriority.Background);
        _list.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, true);
    }

    public bool HandleKey(KeyEventArgs e)
    {
        if (!_popup.IsOpen || e.KeyModifiers != KeyModifiers.None) return false;
        if (e.Key == Key.Escape)
        {
            _dismissedText = _input.Text;
            _popup.IsOpen = false;
            return true;
        }
        if (e.Key is Key.Down or Key.Up)
        {
            var count = _list.Items.Count;
            if (count == 0 || !_list.Items.OfType<ListBoxItem>().Any(item => item.IsEnabled)) return false;
            var direction = e.Key == Key.Down ? 1 : -1;
            var index = _list.SelectedIndex < 0 ? (direction > 0 ? -1 : 0) : _list.SelectedIndex;
            do { index = (index + direction + count) % count; }
            while (_list.Items[index] is not ListBoxItem { IsEnabled: true });
            _list.SelectedIndex = index;
            if (_list.Items[index] is { } item) _list.ScrollIntoView(item);
            return true;
        }
        if (e.Key is Key.Enter or Key.Tab && _list.SelectedItem is ListBoxItem { Tag: Suggestion suggestion })
        {
            Select(suggestion);
            return true;
        }
        return false;
    }

    private void Refresh()
    {
        var text = _input.Text ?? "";
        if (!_input.IsKeyboardFocusWithin || text == _dismissedText)
        {
            _popup.IsOpen = false;
            return;
        }
        _dismissedText = null;
        _list.Items.Clear();
        if (text.StartsWith(MainViewModel.ForgetCommand, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == MainViewModel.ForgetCommand.Length || char.IsWhiteSpace(text[MainViewModel.ForgetCommand.Length])))
        {
            var query = text[MainViewModel.ForgetCommand.Length..].Trim();
            try
            {
                var memories = _viewModel.LoadPersistentMemories();
                for (var i = 0; i < memories.Count; i++)
                {
                    var number = i + 1;
                    if (query.Length > 0 &&
                        !(query.All(char.IsAsciiDigit)
                            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture).StartsWith(query, StringComparison.Ordinal)
                            : memories[i].Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                    Add(new Suggestion($"{number}. {memories[i]}", $"{MainViewModel.ForgetCommand} {number}", number, memories[i]));
                }
                if (_list.Items.Count == 0)
                    AddMessage(memories.Count == 0 ? "No saved memories." : "No matching memories.");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                AddMessage($"Could not load memories: {ex.Message}");
            }
        }
        else if (text.StartsWith('/') && !text.Any(char.IsWhiteSpace))
        {
            foreach (var command in MainViewModel.SlashCommands)
                if (command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                    Add(new Suggestion(command, command));
        }
        if (_list.Items.Count == 0)
        {
            _popup.IsOpen = false;
            return;
        }
        _border.Width = Math.Max(1, _input.Bounds.Width);
        _popup.IsOpen = true;
    }

    private void Add(Suggestion suggestion)
    {
        var text = new TextBlock { Text = suggestion.Text, TextWrapping = TextWrapping.Wrap };
        _list.Items.Add(new ListBoxItem { Content = text, Tag = suggestion });
    }

    private void AddMessage(string message) =>
        _list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, IsEnabled = false });

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse && e.InitialPressMouseButton != MouseButton.Left) return;
        var item = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if (item is { IsEnabled: true, Tag: Suggestion suggestion })
        {
            Select(suggestion);
            e.Handled = true;
        }
    }

    private void Select(Suggestion suggestion)
    {
        var selectingForget = suggestion.Value == MainViewModel.ForgetCommand;
        var value = selectingForget || suggestion.Value == MainViewModel.RememberCommand
            ? suggestion.Value + " " : suggestion.Value;
        _dismissedText = selectingForget ? null : value;
        if (suggestion is { MemoryNumber: int number, Memory: string memory })
            _viewModel.SelectMemoryToForget(number, memory);
        _input.SetCurrentValue(TextBox.TextProperty, value);
        _input.CaretIndex = value.Length;
        _input.Focus();
        if (selectingForget) Refresh();
        else _popup.IsOpen = false;
    }
}
