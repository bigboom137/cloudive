using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cloudive;

/// <param name="Version">Such as 0.13.0.</param>
/// <param name="Page">Where to read about it and download it.</param>
internal sealed record Update(string Version, string Page);

/// <summary>Finds out from GitHub which version of Cloudive is the latest. It never downloads one: that's for the person to do, from the page.</summary>
internal static partial class Updates
{
    private const string Latest = "https://api.github.com/repos/bigboom137/cloudive/releases/latest", Site = "https://github.com/bigboom137/cloudive/";
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    [GeneratedRegex(@"^v([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})\z")] private static partial Regex Tag();

    /// <summary>The latest version, which may well be the one that's running, or null if there's no telling right now.</summary>
    /// <param name="file">What this device installs. The Android app is added to a release a while after the rest.</param>
    /// <param name="web">Tests swap in their own, so that they never use the network.</param>
    public static async Task<Update?> CheckAsync(string file, HttpMessageHandler? web = null)
    {
        try
        {
            using var http = new HttpClient(web ?? new SocketsHttpHandler(), disposeHandler: web is null) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };
            // GitHub turns away callers without a name. It gets nothing else about the person or their device.
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Cloudive");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var release = JsonNode.Parse(await http.GetStringAsync(Latest))!;
            if ((bool?)release["draft"] == true || (bool?)release["prerelease"] == true) return null;
            if (Tag().Match((string)release["tag_name"]!) is not { Success: true } tag) return null;
            if (!release["assets"]!.AsArray().Any(a => (string?)a!["name"] == file)) return null;
            // It gets opened in a browser, so it had better be ours.
            var page = new Uri((string)release["html_url"]!).AbsoluteUri;
            return page.StartsWith(Site, StringComparison.Ordinal) ? new Update(tag.Groups[1].Value, page) : null;
        }
        // No network, a busy GitHub or an answer that makes no sense. None of that is worth bothering anyone with.
        catch (Exception) { return null; }
    }

    /// <summary>Whether one version comes after another. By number, because 0.10.0 comes after 0.9.3.</summary>
    public static bool IsNewer(string version, string than) => Version.TryParse(version, out var a) && Version.TryParse(than, out var b) && a > b;

    /// <summary>Whether it's time to look again. A clock that was wrong for a while mustn't put that off.</summary>
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) => last is not { } then || now - then >= Every || then > now;

    /// <summary>What to remember as the time of a look. Without an answer, an hour is soon enough to try again.</summary>
    public static DateTimeOffset Looked(Update? latest, DateTimeOffset now) => latest is null ? now - Every + TimeSpan.FromHours(1) : now;
}
