using System.Text.Json.Nodes;
using System.Threading.Channels;
using Cloudive.Agent;
using Cloudive.Native;
using Cloudive.Providers;

namespace Cloudive.Link;

/// <summary>
/// Claude, through the Claude Code on the person's PC. The PC keeps the conversation. This sends it what has
/// happened here since the last turn, and works out what Claude's calls mean on this phone's screen.
/// </summary>
/// <param name="moved">Told when the PC has new addresses.</param>
internal sealed class PcConversation(PcLink pc, string model, string system, Speed speed, Action<PcLink>? moved = null, Limits? limits = null) : IConversation, IDisposable
{
    private const string Lost = "Lost contact with your PC. Send your message again to start over.";

    private readonly List<JsonObject> _users = [], _results = [];
    private PcLink _pc = pc;
    private PcLink.Connection? _connection;
    private Channel<JsonObject> _replies = Channel.CreateUnbounded<JsonObject>();
    private (int Width, int Height) _shot = (1, 1);
    private int _turn;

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
        try
        {
            if (_connection is null) await StartAsync(ct);
            var link = _connection!.Link;
            var turn = ++_turn;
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
                    return new ModelTurn((string?)reply["text"] ?? "", (reply["calls"] as JsonArray ?? []).Select(c =>
                        OpenAiTools.Parse((string)c!["id"]!, (string)c["name"]!, (string)c["arguments"]!, CoordinateStyle.Pixels, _shot)).ToList());
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _ = StopAsync(link, turn);
                throw;
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (e is ChannelClosedException || PcLink.IsTrouble(e)))
        {
            Close();
            throw new ProviderException(Lost, e);
        }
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
        if (_pc.Moved(connection) is var now && now != _pc) moved?.Invoke(_pc = now);
        var replies = _replies = Channel.CreateUnbounded<JsonObject>();
        _connection = connection;
        _ = ReadAsync(connection.Link, replies.Writer);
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

    public void Dispose() => Close();
}
