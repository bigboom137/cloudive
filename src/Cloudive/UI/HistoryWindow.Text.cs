using System.Globalization;
using Cloudive.Agent;

namespace Cloudive.UI;

public partial class HistoryWindow
{
    internal static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var (day, time) = (at.LocalDateTime, at.LocalDateTime.ToString("t", CultureInfo.CurrentCulture));
        return ChatLog.Group(at, now) switch
        {
            "Today" or "Yesterday" => time,
            "Earlier" => $"{day.ToString("d", CultureInfo.CurrentCulture)}, {time}",
            _ => $"{day.ToString("dddd", CultureInfo.CurrentCulture)}, {time}",
        };
    }

    /// <summary>What it started with.</summary>
    private static Turn? Request(Chat chat) => chat.Turns.Find(turn => turn.From == From.Person);

    internal static string Plain(Chat chat) => string.Join("\n\n", chat.Turns.Select(turn =>
        $"{(turn.From == From.Person ? "You" : "Cloudive")}: {(turn.From == From.Cloudive ? AnswerText.Plain(turn.Text) : turn.Text)}"));
}
