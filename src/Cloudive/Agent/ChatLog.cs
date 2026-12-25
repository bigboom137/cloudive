using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cloudive.Agent;

/// <summary>Who something in a chat is from. Trouble is what went wrong instead of an answer.</summary>
internal enum From { Person, Cloudive, Trouble }

/// <param name="Look">What to look up on the web to find out more, if anything.</param>
/// <param name="Picture">A small copy of the picture that went with it, as a JPEG. Empty if there was one that isn't kept.</param>
internal sealed record Turn(From From, string Text, DateTimeOffset At, string? Look = null, byte[]? Picture = null);

internal sealed class Chat
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public List<Turn> Turns { get; init; } = [];
    /// <summary>What the person called it, if they did.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Name { get; set; }
    /// <summary>Whether it stays on top, and is kept until the person deletes it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Pinned { get; set; }

    [JsonIgnore] public DateTimeOffset Last => Turns.Count == 0 ? DateTimeOffset.MinValue : Turns.Max(t => t.At);

    /// <summary>What the person called it, or else what they first asked, as far as it fits on a line.</summary>
    [JsonIgnore]
    public string Title
    {
        get
        {
            if (Name is { Length: > 0 }) return Name;
            var words = string.Join(' ', (Turns.FirstOrDefault(t => t.From == From.Person) ?? Turns.FirstOrDefault())?.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? []);
            return words.Length <= 80 ? words : words[..79].TrimEnd() + "…";
        }
    }

    /// <summary>What was said so far, for an AI that wasn't there. The latest is what matters most, so that's what's kept if it's too long.</summary>
    public string Recap(int most = 12_000)
    {
        var lines = new List<string>();
        var length = 0;
        foreach (var turn in Turns.Where(t => t.From != From.Trouble).Reverse())
        {
            var line = $"{(turn.From == From.Person ? "Me" : "You")}: {turn.Text}{(turn.Picture is null ? "" : " (with a picture)")}";
            if (length + line.Length > most)
            {
                lines.Add("…");
                break;
            }
            lines.Add(line);
            length += line.Length;
        }
        lines.Reverse();
        return string.Join("\n\n", lines);
    }
}

/// <summary>Chats, each in a file of its own on this device and nowhere else. Everything in them is thrown away some time after it was said.</summary>
/// <param name="keeps">How long that is, or null for never.</param>
internal sealed class ChatLog(string folder, Func<DateTimeOffset> now, Func<TimeSpan?> keeps)
{
    /// <summary>How long that is, unless the person chooses something else.</summary>
    public static readonly TimeSpan Usual = TimeSpan.FromDays(30);

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string PathOf(string id) => Path.Combine(folder, id + ".json");

    /// <summary>Takes out what's too old. A clock that was wrong for a while mustn't keep something forever.</summary>
    /// <returns>Whether there was any.</returns>
    public bool Trim(Chat chat) => !chat.Pinned && chat.Turns.RemoveAll(IsOld) > 0;

    /// <summary>Whether something in it is too old, and only still there because it's pinned.</summary>
    public bool HasOld(Chat chat) => chat.Turns.Exists(IsOld);

    private bool IsOld(Turn turn) => keeps() is { } most && (now() - turn.At > most || turn.At - now() > TimeSpan.FromDays(1));

    /// <summary>Everything that's saved, what's pinned and then the latest first. What's too old is thrown away on the way.</summary>
    public List<Chat> All()
    {
        var chats = new List<Chat>();
        if (!Directory.Exists(folder)) return chats;
        // All of them at once, because saving one on the way could make it turn up again.
        foreach (var file in Directory.GetFiles(folder))
        {
            Chat? chat = null;
            try { chat = file.EndsWith(".json") ? JsonSerializer.Deserialize<Chat>(File.ReadAllText(file), Json) : null; }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            if (chat?.Turns?.TrueForAll(t => t?.Text is not null) != true)
            {
                // Whatever it was, it can't be read, but it may still say something.
                if (keeps() is { } most && now() - File.GetLastWriteTimeUtc(file) > most) Discard(file);
                continue;
            }
            if (Trim(chat))
            {
                try { Save(chat); }
                // Such as a full phone, which is no reason to show none of them. The next time, this is tried again.
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (chat.Turns.Count > 0) chats.Add(chat);
        }
        return [.. chats.OrderByDescending(c => c.Pinned).ThenByDescending(c => c.Last)];
    }

    public void Save(Chat chat)
    {
        if (chat.Turns.Count == 0)
        {
            Delete(chat);
            return;
        }
        Directory.CreateDirectory(folder);
        var temporary = PathOf(chat.Id) + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(chat, Json), new UTF8Encoding(false));
            File.Move(temporary, PathOf(chat.Id), overwrite: true);
        }
        catch
        {
            // Half of it would otherwise stay behind, even after the chat is deleted.
            Discard(temporary);
            throw;
        }
    }

    public void Delete(Chat chat) => Discard(PathOf(chat.Id));

    public void Clear()
    {
        if (Directory.Exists(folder)) foreach (var file in Directory.EnumerateFiles(folder)) Discard(file);
    }

    private static void Discard(string file)
    {
        try { File.Delete(file); }
        // It gets another chance the next time.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The heading a chat goes under in the list.</summary>
    public static string Group(DateTimeOffset at, DateTimeOffset now) => (now.LocalDateTime.Date - at.LocalDateTime.Date).Days switch
    {
        <= 0 => "Today", 1 => "Yesterday", < 7 => "Past 7 days", _ => "Earlier",
    };
}
