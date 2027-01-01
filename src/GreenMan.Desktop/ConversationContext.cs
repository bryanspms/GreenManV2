using System.Text;
using GreenMan.Core.Interfaces;

namespace GreenMan.Desktop;

internal static class ConversationContext
{
    public static bool TrySelect(IReadOnlyList<ChatMessage> messages, int budget,
        out List<ChatMessage> selected, out int omitted)
    {
        var turns = new List<List<ChatMessage>>();
        foreach (var message in messages)
        {
            if (message.Role == "user" || turns.Count == 0) turns.Add([]);
            turns[^1].Add(message);
        }
        selected = [];
        omitted = 0;
        var used = 0L;
        var first = turns.Count;
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            var size = turns[i].Sum(message => (long)Encoding.UTF8.GetByteCount(message.Content));
            if (used + size > budget) break;
            used += size;
            first = i;
        }
        if (first == turns.Count && turns.Count > 0) return false;
        omitted = turns.Take(first).Sum(turn => turn.Count);
        for (var i = first; i < turns.Count; i++) selected.AddRange(turns[i]);
        return true;
    }
}
