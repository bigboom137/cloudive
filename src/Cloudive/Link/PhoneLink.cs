using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Cloudive.Agent;
using Cloudive.Providers;

namespace Cloudive.Link;

/// <param name="TokenHash">Of what the phone shows to get in, so that this file alone lets nobody in.</param>
public sealed record PairedPhone(string Name, string TokenHash);

public sealed class PhoneLinkSettings
{
    public int Port { get; set; } = LinkProtocol.Port;
    /// <summary>This PC's certificate and its private key, encrypted for this Windows account.</summary>
    public string? ProtectedCertificate { get; set; }
    /// <summary>Replaced rather than changed, because it's read from more than one thread.</summary>
    public IReadOnlyList<PairedPhone> Phones { get; set; } = [];
}

/// <summary>
/// Lets the person's own phones use the Claude Code on this PC. A phone sends what Claude should see and gets back
/// what Claude wants to do, which it does on its own screen. Nothing here lets a phone touch this PC or its files.
/// It only listens while there's a paired phone, or a code waiting for one.
/// </summary>
internal sealed partial class PhoneLink(PhoneLinkSettings settings, Action save) : IDisposable
{
    public static readonly TimeSpan CodeLasts = TimeSpan.FromMinutes(5);
    private const int Guesses = 5, MostStrangers = 12;
    /// <summary>Of one phone at a time. It has a chat, sometimes the lock screen or a check from its settings, and now and then one it lost.</summary>
    private const int MostVisits = 5;

    private sealed class Invitation(string code)
    {
        public string Code { get; } = code;
        public DateTime Ends { get; } = DateTime.UtcNow + CodeLasts;
        public int GuessesLeft { get; set; } = Guesses;
    }

    private readonly object _sync = new();
    private readonly List<(PairedPhone Phone, CancellationTokenSource Stop)> _visits = [];
    private Invitation? _invitation;
    private TcpListener? _listener;
    private X509Certificate2? _certificate;
    private CancellationTokenSource _closed = new();
    private int _strangers;

    // Tests swap these, so that they neither run Claude Code nor open a port to the network.
    internal Func<IEnumerable<string>, IReadOnlyDictionary<string, string>, ILineProcess>? StartClaude { get; init; }
    internal Func<CancellationToken, Task<string>> CheckClaude { get; init; } = ClaudeCode.CheckAsync;
    internal IPAddress ListenOn { get; init; } = IPAddress.Any;
    /// <summary>
    /// How long a phone can say nothing before Claude Code is closed. A chat left open would keep it running for good. The phone
    /// starts it again by itself, or says that it lost contact if it has version 0.12 or earlier.
    /// </summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromHours(2);

    /// <summary>A phone was paired or removed. Can come from any thread.</summary>
    public event Action? Changed;

    /// <summary>Starts listening, if there's a phone that might call.</summary>
    /// <exception cref="ProviderException">It couldn't.</exception>
    public void Start()
    {
        lock (_sync) if (settings.Phones.Count > 0) Listen();
    }

    /// <summary>Makes a code that lets one phone in, once. Any earlier code stops working.</summary>
    public string Invite()
    {
        lock (_sync)
        {
            Listen();
            _invitation = new Invitation(LinkProtocol.NewCode());
            return _invitation.Code;
        }
    }

    public void CancelInvitation()
    {
        lock (_sync)
        {
            _invitation = null;
            if (settings.Phones.Count == 0) StopListening();
        }
    }

    public void Remove(PairedPhone phone)
    {
        lock (_sync)
        {
            settings.Phones = settings.Phones.Where(p => p != phone).ToList();
            foreach (var visit in _visits.Where(v => v.Phone == phone)) _ = visit.Stop.CancelAsync();
            if (settings.Phones.Count == 0 && _invitation is null) StopListening();
        }
        save();
        Changed?.Invoke();
    }

    /// <summary>Where a phone can find this PC, the most likely first.</summary>
    public static IReadOnlyList<string> Addresses()
    {
        try
        {
            return (from network in NetworkInterface.GetAllNetworkInterfaces()
                    where network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    let properties = network.GetIPProperties()
                    // The network with a way out is the one a phone is on too. Those without are VPNs and virtual machines.
                    let way = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))
                    from address in properties.UnicastAddresses
                    where address.Address.AddressFamily == AddressFamily.InterNetwork && !address.Address.ToString().StartsWith("169.254.")
                    orderby way descending
                    select address.Address.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>What to type into the phone.</summary>
    public string Address => (Addresses().FirstOrDefault() ?? Environment.MachineName) + (settings.Port == LinkProtocol.Port ? "" : $":{settings.Port}");

    // ----- listening

    private void Listen()
    {
        if (_listener is not null) return;
        _certificate ??= Certificate();
        var listener = new TcpListener(ListenOn, settings.Port) { ExclusiveAddressUse = true };
        try { listener.Start(); }
        // Something else has the port. A phone paired earlier has to be paired again to learn the new one.
        catch (SocketException) when (settings.Phones.Count == 0)
        {
            listener = new TcpListener(ListenOn, 0);
            listener.Start();
        }
        catch (SocketException e) { throw new ProviderException($"Your phone can't connect to this PC, because another app is using port {settings.Port}.", e); }
        settings.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _listener = listener;
        _closed = new CancellationTokenSource();
        _ = ServeAsync(listener, _certificate, _closed.Token);
    }

    private void StopListening()
    {
        _ = _closed.CancelAsync();
        _listener?.Stop();
        _listener = null;
    }

    private X509Certificate2 Certificate()
    {
        if (AppSettings.Unprotect(settings.ProtectedCertificate) is { Length: > 0 } saved)
        {
            try { return new X509Certificate2(Convert.FromBase64String(saved)); }
            catch (Exception e) when (e is CryptographicException or FormatException) { }
        }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Cloudive", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(50));
        var file = made.Export(X509ContentType.Pfx);
        settings.ProtectedCertificate = AppSettings.Protect(Convert.ToBase64String(file));
        // Phones only trust the certificate they were paired with.
        settings.Phones = [];
        save();
        // Windows can't use the key for TLS straight from memory, only once it has been loaded like this.
        return new X509Certificate2(file);
    }

    private async Task ServeAsync(TcpListener listener, X509Certificate2 certificate, CancellationToken closed)
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(closed); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; }
            catch (SocketException) when (!closed.IsCancellationRequested) { continue; }
            catch (SocketException) { return; }
            _ = HandleAsync(client, certificate, closed);
        }
    }

    private async Task HandleAsync(TcpClient client, X509Certificate2 certificate, CancellationToken closed)
    {
        using var _ = client;
        var stranger = true;
        try
        {
            if (Interlocked.Increment(ref _strangers) > MostStrangers) return;
            LinkProtocol.KeepWatch(client.Client);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(closed);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            await using var secure = new SslStream(client.GetStream());
            await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, limit.Token);
            using var link = new LinkStream(secure);
            if (await link.ReceiveAsync(LinkProtocol.SmallMessage, limit.Token) is not { } hello) return;

            if (hello["pair"] is JsonObject pairing)
            {
                await link.SendAsync(Pair(pairing, LinkProtocol.Fingerprint(certificate)));
                return;
            }
            var token = SHA256.HashData(Convert.FromHexString((string?)hello["token"] ?? ""));
            if (settings.Phones.FirstOrDefault(p => CryptographicOperations.FixedTimeEquals(token, Convert.FromHexString(p.TokenHash))) is not { } phone)
            {
                await link.SendAsync(new JsonObject { ["error"] = "unknown" });
                return;
            }
            Interlocked.Decrement(ref _strangers);
            stranger = false;
            await link.SendAsync(About());

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(closed);
            // Sending can't be cancelled, so a phone that has been removed but doesn't read could otherwise hold on.
            using var cut = stop.Token.Register(client.Dispose);
            Arrive(phone, stop);
            try
            {
                // In case it was removed in the meantime.
                if (settings.Phones.Contains(phone)) await VisitAsync(link, stop.Token);
            }
            finally { lock (_sync) _visits.RemoveAll(v => v.Stop == stop); }
        }
        // It hung up, or it wasn't one of our phones.
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or AuthenticationException or ObjectDisposedException
            or FormatException or InvalidOperationException or ArgumentException or NullReferenceException or System.ComponentModel.Win32Exception) { }
        finally { if (stranger) Interlocked.Decrement(ref _strangers); }
    }

    private void Arrive(PairedPhone phone, CancellationTokenSource stop)
    {
        lock (_sync)
        {
            _visits.Add((phone, stop));
            // Each can have a Claude Code of its own, so the oldest makes way.
            foreach (var old in _visits.Where(v => v.Phone == phone).SkipLast(MostVisits)) _ = old.Stop.CancelAsync();
        }
    }

    private JsonObject About() => new()
    {
        ["name"] = Environment.MachineName,
        ["port"] = settings.Port,
        ["addresses"] = new JsonArray(Addresses().Append($"{Environment.MachineName}.local").Select(a => (JsonNode)a).ToArray()),
    };

    private JsonObject Pair(JsonObject pairing, string fingerprint)
    {
        var (nonce, proof) = (Convert.FromHexString((string)pairing["nonce"]!), Convert.FromHexString((string)pairing["proof"]!));
        var name = new string(((string?)pairing["name"] ?? "").Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
        Invitation? invitation;
        lock (_sync)
        {
            invitation = _invitation;
            if (invitation is null || invitation.Ends < DateTime.UtcNow || invitation.GuessesLeft-- <= 0) return new JsonObject { ["error"] = "expired" };
        }
        var code = LinkProtocol.ReadCode(invitation.Code)!;
        if (!CryptographicOperations.FixedTimeEquals(proof, LinkProtocol.Proof(code, "phone", fingerprint, nonce))) return new JsonObject { ["error"] = "code" };

        var token = RandomNumberGenerator.GetBytes(32);
        lock (_sync)
        {
            // Another phone may have used it while this one's proof was being checked.
            if (_invitation != invitation) return new JsonObject { ["error"] = "expired" };
            _invitation = null;
            settings.Phones = [.. settings.Phones, new PairedPhone(name.Length > 0 ? name : "Phone", Convert.ToHexString(SHA256.HashData(token)))];
        }
        save();
        Changed?.Invoke();
        var reply = About();
        reply["proof"] = Convert.ToHexString(LinkProtocol.Proof(code, "pc", fingerprint, nonce));
        reply["token"] = Convert.ToHexString(token);
        return reply;
    }

    // ----- a paired phone

    /// <summary>One conversation, for as long as the phone stays connected.</summary>
    private async Task VisitAsync(LinkStream link, CancellationToken stop)
    {
        ClaudePlanConversation? conversation = null;
        string? refused = null;
        var asked = new Dictionary<string, string>();
        var (turn, running) = (0, Task.CompletedTask);
        CancellationTokenSource? turnStop = null;
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
        quiet.CancelAfter(Patience);
        try
        {
            while (await link.ReceiveAsync(LinkProtocol.LargestMessage, quiet.Token) is { } message)
            {
                quiet.CancelAfter(Patience);
                switch ((string?)message["do"])
                {
                    case "check":
                        await link.SendAsync(await CheckAsync(stop));
                        break;

                    case "start" when conversation is null:
                        // It ends up on Claude Code's command line, where it mustn't be able to pass for an option.
                        if (ModelName().IsMatch((string)message["model"]!)) conversation = NewConversation(message, asked);
                        else refused = "That can't be the name of a Claude model. Check it in Cloudive's settings on your phone.";
                        break;

                    case "next" when refused is not null:
                        await link.SendAsync(new JsonObject { ["turn"] = (int)message["turn"]!, ["error"] = refused });
                        break;

                    case "next" when conversation is not null:
                        // The one before has already been given up on, but it has to finish before anything is added.
                        turnStop?.Cancel();
                        await running;
                        turnStop?.Dispose();
                        turnStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        turn = (int)message["turn"]!;
                        Add(conversation, message);
                        running = NextAsync(link, conversation, asked, turn, turnStop.Token);
                        _ = StayAwakeAsync(running);
                        break;

                    case "stop" when (int?)message["turn"] == turn:
                        turnStop?.Cancel();
                        break;
                }
            }
        }
        finally
        {
            turnStop?.Cancel();
            await running;
            turnStop?.Dispose();
            conversation?.Dispose();
        }
    }

    /// <summary>The PC would otherwise go to sleep in the middle of a task, since nobody is using it. Some turns take longer than that.</summary>
    private static async Task StayAwakeAsync(Task turn)
    {
        do StayAwake();
        while (await Task.WhenAny(turn, Task.Delay(Awake)) != turn);
    }

    /// <summary>How often <see cref="StayAwake"/> has to be called to keep the PC from going to sleep.</summary>
    private static readonly TimeSpan Awake = TimeSpan.FromSeconds(30);

    private static partial void StayAwake();

    private async Task<JsonObject> CheckAsync(CancellationToken stop)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            return new JsonObject { ["account"] = await CheckClaude(limit.Token), ["models"] = new JsonArray(ClaudeCode.Models.Select(m => (JsonNode)m).ToArray()) };
        }
        catch (ProviderException e) { return new JsonObject { ["error"] = e.Message }; }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return new JsonObject { ["error"] = "Claude Code took too long to answer." }; }
    }

    // With what cloud providers have in theirs, such as the slashes in Amazon's.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/@\[\]-]{0,199}\z")] private static partial Regex ModelName();
    [GeneratedRegex(@"^[a-z_]{1,40}\z")] private static partial Regex ToolName();

    private ClaudePlanConversation NewConversation(JsonObject start, Dictionary<string, string> asked)
    {
        // This ends up on the command line too, and so do the names of the tools.
        var (model, system) = ((string)start["model"]!, (string)start["system"]!);
        if (system.Length == 0 || system[0] == '-') throw new ArgumentException("That can't start a conversation.");
        var tools = start["tools"]!.AsArray().Select(t => ((string)t!["name"]!, (string)t["description"]!, (JsonObject)t["parameters"]!.DeepClone())).ToList();
        if (tools.Count > 20 || !tools.All(t => ToolName().IsMatch(t.Item1))) throw new ArgumentException("Those aren't tools.");
        return new ClaudePlanConversation(model, system, Enum.Parse<Speed>((string)start["speed"]!), StartClaude)
        {
            Tools = tools,
            // What the call means is for the phone to work out.
            ReadCall = (id, name, arguments, _) =>
            {
                asked[id] = arguments;
                return new ToolCall(id, name, []);
            },
        };
    }

    private static void Add(ClaudePlanConversation conversation, JsonObject message)
    {
        var outcomes = (message["results"] as JsonArray ?? []).Select(r => new ToolOutcome(
            new ToolCall((string)r!["id"]!, "", []), (bool)r["error"]!, (string)r["text"]!, LinkProtocol.ReadShot(r["image"]))).ToList();
        if (outcomes.Count > 0) conversation.AddResults(outcomes, null);
        foreach (var user in message["users"] as JsonArray ?? []) conversation.AddUser((string)user!["text"]!, LinkProtocol.ReadShot(user["image"]));
    }

    private static async Task NextAsync(LinkStream link, ClaudePlanConversation conversation, Dictionary<string, string> asked, int turn, CancellationToken stop)
    {
        JsonObject reply;
        try
        {
            var next = await conversation.NextAsync(stop);
            reply = new JsonObject
            {
                ["text"] = next.Text,
                ["calls"] = new JsonArray(next.Calls.Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["arguments"] = asked[c.Id] }).ToArray()),
            };
            asked.Clear();
        }
        catch (OperationCanceledException) { return; }
        catch (ProviderException e) { reply = new JsonObject { ["error"] = e.Message }; }
        catch (Exception e) { reply = new JsonObject { ["error"] = $"Something went wrong on your PC: {e.Message}" }; }
        reply["turn"] = turn;
        // If it has hung up, the loop that reads from it finds out too and tidies up.
        try { await link.SendAsync(reply); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    public void Dispose()
    {
        lock (_sync) StopListening();
        _certificate?.Dispose();
    }
}
