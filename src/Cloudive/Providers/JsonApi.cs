using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cloudive.Providers;

/// <summary>A small JSON client for OpenAI-style APIs, with retries and errors people can act on.</summary>
internal sealed class JsonApi(string provider, string baseUrl, string key)
{
    // Models running on the person's own PC can take minutes over a screenshot.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectCallback = ConnectAsync }) { Timeout = TimeSpan.FromMinutes(10) };

    public Task<JsonNode> PostAsync(string path, JsonObject body, CancellationToken ct) => SendAsync(HttpMethod.Post, path, body, ct);
    public Task<JsonNode> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    /// <summary>
    /// Windows tries "localhost" as an IPv6 address first and takes two seconds to give up on it. Ollama and most other
    /// local servers only answer on IPv4, so that goes first here.
    /// </summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var server = context.DnsEndPoint;
        if (server.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            try { return await OpenAsync(new IPEndPoint(IPAddress.Loopback, server.Port), ct); }
            catch (SocketException) { return await OpenAsync(new IPEndPoint(IPAddress.IPv6Loopback, server.Port), ct); }
        }
        return await OpenAsync(server, ct);
    }

    private static async Task<Stream> OpenAsync(EndPoint server, CancellationToken ct)
    {
        var socket = server is IPEndPoint ip
            ? new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            : new Socket(SocketType.Stream, ProtocolType.Tcp);
        socket.NoDelay = true;
        try
        {
            await socket.ConnectAsync(server, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        if (!Uri.TryCreate($"{baseUrl.TrimEnd('/')}/{path}", UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ProviderException($"The web address for {provider} isn't valid. Check it in Settings.");

        var json = body?.ToJsonString();
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, uri);
            if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            try
            {
                using var response = await Http.SendAsync(request, ct);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode)
                    return JsonNode.Parse(text) ?? throw new ProviderException($"{provider} sent an empty reply.");

                var status = (int)response.StatusCode;
                if (attempt < 2 && status is 429 or >= 500)
                {
                    var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    if (wait <= TimeSpan.FromSeconds(20))
                    {
                        await Task.Delay(wait, ct);
                        continue;
                    }
                }
                throw ProviderException.FromStatus(provider, status, Detail(text));
            }
            catch (HttpRequestException e)
            {
                throw new ProviderException(uri.IsLoopback
                    ? $"Couldn't reach {provider} at {baseUrl}. Is it running?"
                    : $"Couldn't reach {provider}. Check your internet connection.", e);
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new ProviderException($"{provider} took too long to reply.", e);
            }
            catch (JsonException e)
            {
                throw new ProviderException($"{provider} sent a reply Cloudive couldn't read. Check the web address in Settings.", e);
            }
        }
    }

    private static string Detail(string body)
    {
        try
        {
            var root = JsonNode.Parse(body);
            // Gemini wraps its errors in a list.
            var error = (root is JsonArray { Count: > 0 } list ? list[0] : root)?["error"];
            return error switch
            {
                JsonObject o => o["message"]?.ToString() ?? "",
                JsonValue v => v.ToString(),
                _ => "",
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return ""; }
    }
}
