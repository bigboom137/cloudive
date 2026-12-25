using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cloudive.Providers;

namespace Cloudive.Link;

/// <summary>A PC this phone is paired with: where it might be, how to recognise it, and what gets the phone in.</summary>
public sealed record PcLink(string Name, IReadOnlyList<string> Addresses, int Port, string Fingerprint, string Token)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(8);
    private const string Unreachable = "Couldn't reach your PC. Check that it's on, that Cloudive is open there, and that this phone is on the same network.";

    // ----- kept the way an API key is, since the token is as good as one

    public string Write() => new JsonObject
    {
        ["name"] = Name, ["port"] = Port, ["fingerprint"] = Fingerprint, ["token"] = Token,
        ["addresses"] = new JsonArray(Addresses.Select(a => (JsonNode)a).ToArray()),
    }.ToJsonString();

    public static PcLink? Read(string saved)
    {
        if (saved.Length == 0) return null;
        try { return From(JsonNode.Parse(saved)!, null, null); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NullReferenceException) { return null; }
    }

    private static PcLink From(JsonNode about, string? typed, string? fingerprint) => new(
        (string)about["name"]!,
        // What was typed is known to work, so it goes first.
        about["addresses"]!.AsArray().Select(a => (string)a!).Prepend(typed ?? "").Where(a => a.Length > 0).Distinct().Take(12).ToList(),
        (int)about["port"]!, fingerprint ?? (string)about["fingerprint"]!, (string)about["token"]!);

    // ----- pairing

    /// <summary>Swaps the code shown on the PC for a lasting way in.</summary>
    public static async Task<PcLink> PairAsync(string address, string typedCode, string phone, CancellationToken ct)
    {
        var code = LinkProtocol.ReadCode(typedCode) ?? throw new ProviderException("That isn't a whole code. It's 8 letters and numbers, such as K7QM-2XPA.");
        var (host, port) = ReadAddress(address);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            using var connection = await ConnectAsync(host, port, null, limit.Token);
            var nonce = RandomNumberGenerator.GetBytes(16);
            await connection.Link.SendAsync(new JsonObject
            {
                ["pair"] = new JsonObject
                {
                    ["name"] = phone, ["nonce"] = Convert.ToHexString(nonce),
                    ["proof"] = Convert.ToHexString(LinkProtocol.Proof(code, "phone", connection.Fingerprint, nonce)),
                },
            });
            var reply = await connection.Link.ReceiveAsync(LinkProtocol.SmallMessage, limit.Token) ?? throw new IOException("It hung up.");
            switch ((string?)reply["error"])
            {
                case "code": throw new ProviderException("That isn't the code your PC is showing. Check it and try again.");
                case not null: throw new ProviderException("That code has run out. On your PC, choose Get another code.");
            }
            // It has to know the code as well, or this could be something pretending to be the PC.
            var expected = LinkProtocol.Proof(code, "pc", connection.Fingerprint, nonce);
            if (!CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString((string?)reply["proof"] ?? "")))
                throw new ProviderException("Whatever answered at that address isn't your PC. Check the address.");
            return From(reply, host, connection.Fingerprint);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsTrouble(e)) { throw new ProviderException(Unreachable, e); }
    }

    private static (string Host, int Port) ReadAddress(string typed)
    {
        typed = typed.Trim();
        var colon = typed.LastIndexOf(':');
        var (host, port) = colon > 0 && int.TryParse(typed[(colon + 1)..], out var given) && given is > 0 and < 65536 ? (typed[..colon], given) : (typed, LinkProtocol.Port);
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? throw new ProviderException("Enter the address your PC shows, such as 192.168.1.20.") : (host, port);
    }

    // ----- connecting

    internal sealed class Connection(TcpClient client, LinkStream link, string fingerprint) : IDisposable
    {
        public LinkStream Link => link;
        public string Fingerprint => fingerprint;
        /// <summary>What the PC said about itself, which is where to find it from now on.</summary>
        public JsonObject About { get; set; } = [];

        public void Dispose()
        {
            link.Dispose();
            client.Dispose();
        }
    }

    /// <summary>Connects to the PC at whichever of its addresses works from here.</summary>
    internal async Task<Connection> OpenAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            var connection = await FirstAsync(limit.Token);
            try
            {
                await connection.Link.SendAsync(new JsonObject { ["token"] = Token });
                connection.About = await connection.Link.ReceiveAsync(LinkProtocol.SmallMessage, limit.Token) ?? throw new IOException("It hung up.");
                if (connection.About["error"] is not null) throw new ProviderException("Your PC doesn't know this phone any more. Connect to it again in Settings.");
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsTrouble(e)) { throw new ProviderException(Unreachable, e); }
    }

    private async Task<Connection> FirstAsync(CancellationToken limit)
    {
        var won = CancellationTokenSource.CreateLinkedTokenSource(limit);
        // All at once, because one that's gone can take a long time to say so.
        var attempts = Addresses.Select(a => ConnectAsync(a, Port, Fingerprint, won.Token)).ToList();
        Exception? problem = null;
        while (attempts.Count > 0)
        {
            var done = await Task.WhenAny(attempts);
            attempts.Remove(done);
            try
            {
                var connection = await done;
                foreach (var late in attempts) _ = late.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
                // Something at an old address of the PC can take a connection and then say nothing, for good.
                _ = won.CancelAsync();
                return connection;
            }
            catch (Exception e) when (IsTrouble(e)) { problem = e; }
        }
        throw problem ?? new IOException("There's no address to try.");
    }

    /// <param name="expected">The certificate it must have, or null while pairing, when its proof is what shows that it's the right one.</param>
    private static async Task<Connection> ConnectAsync(string host, int port, string? expected, CancellationToken ct)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, ct);
            LinkProtocol.KeepWatch(client.Client);
            var seen = "";
            var secure = new SslStream(client.GetStream());
            await secure.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "cloudive",
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is not null && (seen = LinkProtocol.Fingerprint(certificate)).Length > 0 && (expected is null || seen == expected),
            }, ct);
            return new Connection(client, new LinkStream(secure), seen);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal static bool IsTrouble(Exception e) =>
        e is IOException or SocketException or AuthenticationException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or FormatException or NullReferenceException;

    // ----- what the settings screen asks

    /// <summary>Says how Claude Code is signed in on the PC, and which models it has.</summary>
    public async Task<(string Account, IReadOnlyList<string> Models)> CheckAsync(CancellationToken ct)
    {
        using var connection = await OpenAsync(ct);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(40));
            await connection.Link.SendAsync(new JsonObject { ["do"] = "check" });
            var reply = await connection.Link.ReceiveAsync(LinkProtocol.SmallMessage, limit.Token) ?? throw new IOException("It hung up.");
            if ((string?)reply["error"] is { } error) throw new ProviderException($"Your PC answered, but: {error}");
            return ((string)reply["account"]!, reply["models"]!.AsArray().Select(m => (string)m!).ToList());
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsTrouble(e)) { throw new ProviderException(Unreachable, e); }
    }

    /// <summary>The same PC, with where it says it is now.</summary>
    internal PcLink Moved(Connection connection)
    {
        try
        {
            // What was typed stays first and is kept, because the PC doesn't know it if it's a name, or a way in from elsewhere.
            var addresses = connection.About["addresses"]!.AsArray().Select(a => (string)a!).Prepend(Addresses[0]).Distinct().Take(12).ToList();
            return addresses.Order().SequenceEqual(Addresses.Order()) ? this : this with { Addresses = addresses };
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or NullReferenceException) { return this; }
    }
}
