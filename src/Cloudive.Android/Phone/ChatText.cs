using System.Text;
using Cloudive.Agent;

namespace Cloudive.Phone;

/// <summary>A chat as plain text, to be pasted or sent anywhere.</summary>
internal static class ChatText
{
    /// <summary>Android only passes on so much from one app to another.</summary>
    private const int Most = 200_000;

    /// <param name="day">How a day is written.</param>
    public static string Of(Chat chat, Func<DateTimeOffset, string> day, int most = Most)
    {
        var parts = new List<string>();
        var length = 0;
        var cut = false;
        // What was said last matters most.
        for (var i = chat.Turns.Count - 1; i >= 0 && !cut; i--)
        {
            var turn = chat.Turns[i];
            if (turn.From == From.Trouble) continue;
            var part = turn.From == From.Person ? $"Me: {turn.Text}{(turn.Picture is null ? "" : " (with a picture)")}" : $"Cloudive: {AnswerText.Plain(turn.Text)}";
            if (chat.Turns.Take(i).LastOrDefault(t => t.From != From.Trouble) is not { } before || before.At.LocalDateTime.Date != turn.At.LocalDateTime.Date) part = $"{day(turn.At)}\n\n{part}";
            if (cut = parts.Count > 0 && length + part.Length > most) parts.Add("(What was said before this has been left out.)");
            else parts.Add(part.Length > most ? part[..most] + "…" : part);
            length += part.Length;
        }
        parts.Reverse();
        return new StringBuilder(chat.Title).Append("\n\n").AppendJoin("\n\n", parts).ToString();
    }
}
