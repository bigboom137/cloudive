using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>
/// Offers Cloudive's tools to a local AI program over MCP. It only listens on this PC, and only answers callers
/// that have the token, because whoever can call it can use the mouse and keyboard.
/// </summary>
internal sealed class ToolServer : IDisposable
{
    public sealed class Call(string name, JsonNode arguments, string? toolUseId)
    {
        private readonly TaskCompletionSource<JsonObject> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string Name { get; } = name;
        public JsonNode Arguments { get; } = arguments;
        /// <summary>The model's own ID for this call, if the program passed it on.</summary>
        public string? ToolUseId { get; } = toolUseId;
        public Task<JsonObject> Answered => _answer.Task;

        public void Answer(string text, bool isError, Shot? image = null)
        {
            var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
            if (image is not null) content.Add(new JsonObject { ["type"] = "image", ["data"] = image.Base64, ["mimeType"] = image.MediaType });
            _answer.TrySetResult(new JsonObject { ["content"] = content, ["isError"] = isError });
        }
    }

    private readonly HttpListener _listener;
    private readonly JsonArray _tools;
    private readonly Action<Call> _onCall;

    public string Url { get; }
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public ToolServer(IEnumerable<(string Name, string Description, JsonObject Parameters)> tools, Action<Call> onCall)
    {
        _onCall = onCall;
        _tools = new JsonArray(tools.Select(t => (JsonNode)new JsonObject
        {
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["inputSchema"] = t.Parameters.DeepClone(),
        }).ToArray());
        (_listener, Url) = Listen();
        _ = ServeAsync();
    }

    private static (HttpListener, string) Listen()
    {
        for (var attempt = 0; ; attempt++)
        {
            // HttpListener can't pick a free port itself, and a random one may be taken.
            var url = $"http://127.0.0.1:{Random.Shared.Next(49152, 65535)}/mcp";
            var listener = new HttpListener();
            listener.Prefixes.Add(url + "/");
            try
            {
                listener.Start();
                return (listener, url);
            }
            catch (HttpListenerException) when (attempt < 20) { listener.Close(); }
        }
    }

    private async Task ServeAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = HandleAsync(context);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            var (status, body) = await ReplyAsync(context.Request);
            context.Response.StatusCode = status;
            if (body is not null)
            {
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body.ToJsonString()));
            }
            context.Response.Close();
        }
        // The caller went away, which is normal when a task is interrupted.
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException) { }
    }

    private async Task<(int Status, JsonObject? Body)> ReplyAsync(HttpListenerRequest request)
    {
        // Browsers send an Origin and the program we started doesn't, so this keeps web pages out.
        var token = Encoding.UTF8.GetBytes(request.Headers["Authorization"] ?? "");
        if (request.Headers["Origin"] is not null || !CryptographicOperations.FixedTimeEquals(token, Encoding.UTF8.GetBytes($"Bearer {Token}"))) return (401, null);
        if (request.HttpMethod != "POST") return (405, null);

        JsonNode? message;
        using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
        {
            try { message = JsonNode.Parse(await reader.ReadToEndAsync()); }
            catch (JsonException) { return (400, null); }
        }
        if (message is not JsonObject || message["id"] is not { } id) return (202, null);

        var result = message["method"]?.ToString() switch
        {
            "initialize" => new JsonObject
            {
                ["protocolVersion"] = message["params"]?["protocolVersion"]?.ToString() ?? "2025-06-18",
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = "cloudive", ["version"] = "1" },
            },
            "ping" => new JsonObject(),
            "tools/list" => new JsonObject { ["tools"] = _tools.DeepClone() },
            "tools/call" => await RunAsync(message["params"]),
            _ => null,
        };

        var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
        if (result is null) reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" };
        else reply["result"] = result;
        return (200, reply);
    }

    private Task<JsonObject> RunAsync(JsonNode? parameters)
    {
        var call = new Call(parameters?["name"]?.ToString() ?? "", parameters?["arguments"]?.DeepClone() ?? new JsonObject(),
            parameters?["_meta"]?["claudecode/toolUseId"]?.ToString());
        _onCall(call);
        return call.Answered;
    }

    public void Dispose() => _listener.Close();
}
