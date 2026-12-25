using System.Text.Json.Nodes;
using System.Threading.Channels;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;

namespace Cloudive.Link;

/// <summary>
/// Claude, through the Claude Code on the person's PC. The PC keeps the conversation. This sends it what has
/// happened here since the last turn, and works out what Claude's calls mean on this phone's screen. If the PC loses
/// the conversation, the next one there is told what was said.
/// </summary>
/// <param name="moved">Told when the PC has new addresses.</param>
internal sealed class PcConversation(PcLink pc, string model, string system, Speed speed, Action<PcLink>? moved = null, Limits? limits = null) : IConversation, IDisposable
{
    private const string Lost = "Lost contact with your PC. Send your message again to go on.";
    private const int LongestRecap = 12_000, LongestInRecap = 4_000;

    private readonly List<JsonObject> _users = [], _results = [];
    private readonly List<string> _said = [];
    private PcLink _pc = pc;
    private PcLink.Connection? _connection;
    private Channel<JsonObject> _replies = Channel.CreateUnbounded<JsonObject>();
    private (int Width, int Height) _shot = (1, 1);
    private int _turn;
    private volatile bool _disposed;

    public void AddUser(string text, Shot? screenshot)
    {
        if (screenshot is not null) _shot = (screenshot.Width, screenshot.Height);
        _users.Add(new JsonObject { ["text"] = text, ["image"] = LinkProtocol.Write(screenshot) });
    }

    public void AddResults(IReadOnlyList<ToolOutcome> outcomes, Shot? current)
    {
        for (var i = 0; i < outcomes.Count; i++)
        {
            var image = outcomes[i].Image ?? (i == outcomes.Count - 1 ? current : null);
            if (image is not null && !JsonConversation.IsZoom(outcomes[i])) _shot = (image.Width, image.Height);
            _results.Add(new JsonObject { ["id"] = outcomes[i].Call.Id, ["text"] = outcomes[i].Text, ["error"] = outcomes[i].IsError, ["image"] = LinkProtocol.Write(image) });
        }
    }

    public async Task<ModelTurn> NextAsync(CancellationToken ct)
    {
        // A connection that has been waiting can be gone without a sign, such as when the PC slept or the phone changed
        // networks. If there's only a message to pass on, rather than the results of something half done, it can go again.
        var again = _connection is not null && _results.Count == 0 ? _users.Select(u => (JsonObject)u.DeepClone()).ToList() : [];
        if (await AskAsync(ct) is { } turn) return turn;
        if (again.Count > 0)
        {
            _users.AddRange(again);
            if (await AskAsync(ct) is { } second) return second;
        }
        throw new ProviderException(Lost);
    }

    /// <summary>Claude's next turn, or null if the connection broke.</summary>
    private async Task<ModelTurn?> AskAsync(CancellationToken ct)
    {
        var before = _said.Count;
        try
        {
            // Before anything else goes with them.
            var asked = _users.Select(u => (string)u["text"]!).ToList();
            if (_connection is null) await StartAsync(ct);
            var link = _connection!.Link;
            var turn = ++_turn;
            asked.ForEach(text => Note("Me", text));
            var message = new JsonObject { ["do"] = "next", ["turn"] = turn, ["users"] = Take(_users), ["results"] = Take(_results) };
            // On a slow network this can take a moment. Stop shouldn't have to wait for it.
            var sending = link.SendAsync(message);
            try
            {
                await sending.WaitAsync(ct);
                while (true)
                {
                    var reply = await _replies.Reader.ReadAsync(ct);
                    // Something that was given up on.
                    if ((int?)reply["turn"] != turn) continue;
                    if ((string?)reply["error"] is { } error) throw new ProviderException(error);
                    var said = (string?)reply["text"] ?? "";
                    if (said.Length > 0) Note("You", said);
                    return new ModelTurn(said, (reply["calls"] as JsonArray ?? []).Select(c =>
                        OpenAiTools.Parse((string)c!["id"]!, (string)c["name"]!, (string)c["arguments"]!, CoordinateStyle.Pixels, _shot)).ToList());
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _ = StopAsync(link, turn);
                throw;
            }
        }
        catch (Exception e) when (e is ChannelClosedException || PcLink.IsTrouble(e))
        {
            // Stopping can close the connection before word of it gets here. That isn't trouble.
            ct.ThrowIfCancellationRequested();
            Close();
            _said.RemoveRange(before, _said.Count - before);
            return null;
        }
    }

    // The end is what matters, because that's where the message is when something else goes with it.
    private void Note(string who, string text) => _said.Add($"{who}: {(text.Length > LongestInRecap ? "…" + text[^LongestInRecap..] : text)}");

    /// <summary>What was said before, for a Claude that wasn't there. The latest is what's kept if it's too long.</summary>
    private string Recap()
    {
        var length = 0;
        var kept = _said.AsEnumerable().Reverse().TakeWhile(line => (length += line.Length) <= LongestRecap).Reverse();
        return $"(We talked before, but you can't see that any more. This is what was said:)\n\n{string.Join("\n\n", kept)}\n\n(And now:)\n\n";
    }

    private static JsonArray Take(List<JsonObject> waiting)
    {
        var all = new JsonArray(waiting.ToArray<JsonNode>());
        waiting.Clear();
        return all;
    }

    private static async Task StopAsync(LinkStream link, int turn)
    {
        try { await link.SendAsync(new JsonObject { ["do"] = "stop", ["turn"] = turn }); }
        catch (Exception e) when (PcLink.IsTrouble(e)) { }
    }

    private async Task StartAsync(CancellationToken ct)
    {
        // These answered a conversation that's gone.
        _results.Clear();
        if (_users.Count == 0) throw new ProviderException(Lost);
        var connection = await _pc.OpenAsync(ct);
        _connection = connection;
        if (_disposed)
        {
            Close();
            throw new OperationCanceledException(ct);
        }
        if (_pc.Moved(connection) is var now && now != _pc) moved?.Invoke(_pc = now);
        var replies = _replies = Channel.CreateUnbounded<JsonObject>();
        _ = ReadAsync(connection.Link, replies.Writer);
        if (_said.Count > 0) _users[0]["text"] = Recap() + (string)_users[0]["text"]!;
        await connection.Link.SendAsync(new JsonObject
        {
            ["do"] = "start", ["model"] = model, ["system"] = system, ["speed"] = speed.ToString(),
            ["tools"] = new JsonArray(OpenAiTools.Definitions(CoordinateStyle.Pixels, limits)
                .Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Parameters }).ToArray()),
        });
    }

    private static async Task ReadAsync(LinkStream link, ChannelWriter<JsonObject> replies)
    {
        try
        {
            while (await link.ReceiveAsync(LinkProtocol.LargestMessage, default) is { } reply) replies.TryWrite(reply);
        }
        catch (Exception e) when (PcLink.IsTrouble(e)) { }
        replies.TryComplete();
    }

    private void Close()
    {
        _connection?.Dispose();
        _connection = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Close();
    }
}
