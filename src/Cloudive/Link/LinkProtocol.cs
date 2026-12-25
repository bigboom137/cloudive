using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cloudive.Native;

namespace Cloudive.Link;

/// <summary>
/// What a phone and a PC agree on so that the phone can use the PC's Claude Code. They talk JSON over TLS. The PC
/// makes its own certificate, and pairing is how each side learns that it has the right one at the other end.
/// </summary>
internal static class LinkProtocol
{
    public const int Port = 47860;
    /// <summary>The most a stranger can send, and the most a paired phone can. Screenshots are the only big thing.</summary>
    public const int SmallMessage = 8 * 1024, LargestMessage = 48 * 1024 * 1024;

    // Without the ones that look alike.
    private const string Letters = "23456789ABCDEFGHJKMNPQRSTVWXYZ";
    private const int CodeLength = 8, Rounds = 200_000;

    public static string NewCode()
    {
        var code = RandomNumberGenerator.GetString(Letters, CodeLength);
        return $"{code[..4]}-{code[4..]}";
    }

    /// <summary>The code without whatever spaces, dashes and small letters it was typed with, or null if it can't be one.</summary>
    public static string? ReadCode(string typed)
    {
        var code = new string(typed.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        return code.Length == CodeLength && code.All(Letters.Contains) ? code : null;
    }

    public static string Fingerprint(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    /// <summary>
    /// Shows that its maker knows the code, for this certificate only, so someone in the middle can't pass it on. It's
    /// slow to work out, so that they can't find the code from it in the few minutes that the code lasts either.
    /// </summary>
    public static byte[] Proof(string code, string side, string fingerprint, byte[] nonce)
    {
        var salt = Encoding.UTF8.GetBytes($"cloudive {fingerprint} {Convert.ToHexString(nonce)}");
        var key = Rfc2898DeriveBytes.Pbkdf2(code, salt, Rounds, HashAlgorithmName.SHA256, 32);
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(side));
    }

    /// <summary>Notices within a minute when the other side has gone without saying so.</summary>
    public static void KeepWatch(Socket socket)
    {
        socket.NoDelay = true;
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 20);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 5);
        if (!OperatingSystem.IsAndroid()) return;
        // All of that only counts while nothing is being sent. Otherwise Android would go on trying to deliver a message
        // to a PC that went to sleep for a quarter of an hour. This is TCP_USER_TIMEOUT, in milliseconds. Windows gives up soon enough by itself.
        try { socket.SetRawSocketOption(6, 18, BitConverter.GetBytes(45_000)); }
        catch (SocketException) { }
    }

    public static JsonObject? Write(Shot? shot) => shot is null ? null : new JsonObject
    {
        ["type"] = shot.MediaType, ["width"] = shot.Width, ["height"] = shot.Height, ["data"] = shot.Base64,
    };

    public static Shot? ReadShot(JsonNode? node) => node is null ? null
        : new Shot(Convert.FromBase64String((string)node["data"]!), (string)node["type"]!, (int)node["width"]!, (int)node["height"]!);
}

/// <summary>Sends and receives whole JSON messages, each with its length in front.</summary>
internal sealed class LinkStream(Stream stream) : IDisposable
{
    private readonly SemaphoreSlim _sending = new(1);

    /// <summary>Can't be cancelled, because half a message would make the rest unreadable. Dispose this to give up.</summary>
    public async Task SendAsync(JsonObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var framed = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(framed, body.Length);
        body.CopyTo(framed, 4);
        await _sending.WaitAsync();
        try
        {
            await stream.WriteAsync(framed);
            await stream.FlushAsync();
        }
        finally { _sending.Release(); }
    }

    /// <summary>The next message, or null once the other side has hung up.</summary>
    /// <exception cref="IOException">The connection broke, or that wasn't a message.</exception>
    public async Task<JsonObject?> ReceiveAsync(int limit, CancellationToken ct)
    {
        var length = new byte[4];
        if (await stream.ReadAtLeastAsync(length, 4, throwOnEndOfStream: false, ct) < 4) return null;
        var size = BinaryPrimitives.ReadInt32BigEndian(length);
        if (size < 2 || size > limit) throw new IOException("That message is too long.");
        var body = new byte[size];
        await stream.ReadExactlyAsync(body, ct);
        try { return JsonNode.Parse(body) as JsonObject ?? throw new IOException("That isn't a message."); }
        catch (JsonException e) { throw new IOException("That isn't a message.", e); }
    }

    public void Dispose() => stream.Dispose();
}
