using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cloudive.Providers;

/// <summary>A small JSON client for OpenAI-style APIs, with retries and errors people can act on.</summary>
internal sealed partial class JsonApi(string provider, string baseUrl, string key)
{
    // Models running on the person's own PC can take minutes over a screenshot.
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);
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

        var near = IsNear(uri);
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
                // OpenAI's way of saying so, which no amount of waiting changes.
                if (status == 429 && text.Contains("insufficient_quota")) status = 402;
                var asked = AskedWait(response, text);
                if (attempt < 2 && status is 429 or >= 500 && (asked ?? TimeSpan.FromSeconds(Math.Pow(2, attempt))) is var wait && wait <= LongestWait)
                {
                    await Task.Delay(wait, ct);
                    continue;
                }
                throw ProviderException.FromStatus(provider, status, Detail(text), asked);
            }
            // The Wi-Fi may only have dropped for a moment, which shouldn't end a long task.
            catch (HttpRequestException) when (attempt < 2 && !near) { await Task.Delay(TimeSpan.FromSeconds(attempt + 1), ct); }
            catch (HttpRequestException e)
            {
                throw new ProviderException(near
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

    /// <summary>Whether it's a program on this computer or network, rather than something on the internet.</summary>
    internal static bool IsNear(Uri uri) => uri.IsLoopback || !uri.Host.Contains('.') || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
        || IPAddress.TryParse(uri.Host, out var address) && address.GetAddressBytes() is [10, ..] or [192, 168, ..] or [172, >= 16 and <= 31, ..] or [100, >= 64 and <= 127, ..];

    /// <summary>Negative or nonsense counts as not having asked.</summary>
    private static TimeSpan? AskedWait(HttpResponseMessage response, string body)
    {
        var wait = response.Headers.RetryAfter is { } after ? after.Delta ?? after.Date - DateTimeOffset.UtcNow
            // Gemini puts it here instead.
            : RetryDelay().Match(body) is { Success: true } found && double.TryParse(found.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? TimeSpan.FromSeconds(Math.Min(seconds, 1e6)) : null;
        return wait >= TimeSpan.Zero ? wait : null;
    }

    [GeneratedRegex(@"""retryDelay""\s*:\s*""([\d.]+)s""")]
    private static partial Regex RetryDelay();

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
