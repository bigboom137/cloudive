using System.Globalization;
using Cloudive.Agent;

namespace Cloudive.Phone;

/// <summary>A chat in which something was found.</summary>
/// <param name="Turn">Where in it, or null if it's only in the title.</param>
/// <param name="Around">The words around it, on one line.</param>
/// <param name="Marks">Which parts of those were looked for.</param>
internal sealed record Found(Chat Chat, Turn? Turn, string Around, IReadOnlyList<(int From, int Length)> Marks);

/// <summary>Looks through chats for words, whatever their case or accents, in any order.</summary>
internal static class ChatSearch
{
    private const CompareOptions Alike = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
    /// <summary>How much is shown before and after what was found.</summary>
    private const int Before = 30, After = 110;

    /// <param name="chats">In the order they're to be listed in.</param>
    public static List<Found> Find(IEnumerable<Chat> chats, string words)
    {
        var wanted = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return wanted.Length == 0 ? [] : [.. chats.Select(chat => In(chat, wanted)).OfType<Found>()];
    }

    private static Found? In(Chat chat, string[] wanted)
    {
        // The latest is the likeliest to be meant, and what went wrong says nothing.
        foreach (var turn in chat.Turns.AsEnumerable().Reverse())
        {
            if (turn.From == From.Trouble || !Has(turn.Text, wanted)) continue;
            var line = OneLine(turn.From == From.Cloudive ? AnswerText.Plain(turn.Text) : turn.Text);
            // It may only have been in the marks that answers are written with.
            if (Has(line, wanted)) return Around(chat, turn, line, wanted);
        }
        return Has(chat.Title, wanted) ? new Found(chat, null, "", []) : null;
    }

    private static bool Has(string text, string[] wanted) => Array.TrueForAll(wanted, word => Place(text, word, 0) is not null);

    private static (int At, int Length)? Place(string text, string word, int from)
    {
        var at = CultureInfo.CurrentCulture.CompareInfo.IndexOf(text.AsSpan(from), word, Alike, out var length);
        return at < 0 || length == 0 ? null : (from + at, length);
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static Found Around(Chat chat, Turn turn, string line, string[] wanted)
    {
        // All of it as it was typed, if it's there like that.
        var first = Place(line, string.Join(' ', wanted), 0)?.At ?? wanted.Min(word => Place(line, word, 0)!.Value.At);
        var from = first <= Before ? 0 : line.IndexOf(' ', first - Before) is >= 0 and var space && space < first ? space + 1 : first;
        var to = line.Length - first <= After ? line.Length : line.LastIndexOf(' ', first + After) is var end && end > first ? end : first + After;
        if (from > 0 && char.IsLowSurrogate(line[from])) from--;
        if (to < line.Length && char.IsLowSurrogate(line[to])) to++;
        var shown = $"{(from > 0 ? "…" : "")}{line[from..to]}{(to < line.Length ? "…" : "")}";
        var marks = new List<(int, int)>();
        foreach (var word in wanted)
            for (var at = 0; Place(shown, word, at) is { } place; at = place.At + place.Length) marks.Add(place);
        return new Found(chat, turn, shown, marks);
    }
}
