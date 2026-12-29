using System.Drawing;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cloudive.Native;

/// <param name="Bounds">Where it is on the desktop, in the pixels Hyprland lays windows out in. With scaling, those are larger than real ones.</param>
/// <param name="SpecialWorkspace">The one that's shown on top of the other, or empty if there's none.</param>
/// <param name="Turned">How it's turned, as Wayland counts that: 1 is a quarter turn, 4 and up are mirrored.</param>
internal sealed record Monitor(string Name, Rectangle Bounds, double Scale, int Turned, bool Focused, string Workspace, string SpecialWorkspace)
{
    /// <summary>What's left of it next to panels and the like.</summary>
    public Rectangle Usable { get; init; } = Bounds;
}

/// <param name="Recent">0 for the window that has the keyboard, 1 for the one before it, and so on.</param>
internal sealed record Client(string Address, string Class, string FirstClass, string Title, int Process, Rectangle Bounds, bool Floating, bool Pinned, bool Fullscreen, string Workspace, int Recent, bool XWayland)
{
    /// <summary>Whether it's shown on top of a full-screen window. Null if Hyprland doesn't say, as before 0.57.</summary>
    public bool? OverFullscreen { get; init; }

    public bool Ours => Process == Environment.ProcessId;
}

/// <summary>
/// Asks Hyprland about its windows, screens and shortcuts, over the same sockets hyprctl uses. Since 0.55 it can be set up in
/// Lua, and since 0.57 only in that. Then the requests that change something are in Lua as well, and the old ones don't work.
/// </summary>
internal sealed class Hyprland : IDisposable
{
    private readonly string _folder;
    private readonly CancellationTokenSource _closed = new();
    private bool? _lua;
    private volatile string _last = "";

    /// <summary>The person's settings for Hyprland were read again, which forgets the shortcuts it was given since.</summary>
    public event Action? Reloaded;

    /// <summary>Null if it isn't running.</summary>
    public static string? Folder => Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE") is { Length: > 0 } instance
        ? Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/run/user/1000", "hypr", instance) : null;

    public Hyprland(string folder)
    {
        _folder = folder;
        if (Active() is { Ours: false } now) _last = now.Address;
        _ = ListenAsync();
    }

    // ----- asking

    /// <returns>What it said, which is "ok" for something it did.</returns>
    /// <exception cref="InvalidOperationException">It doesn't answer.</exception>
    public string Ask(string request)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { ReceiveTimeout = 3000, SendTimeout = 3000 };
            socket.Connect(new UnixDomainSocketEndPoint(Path.Combine(_folder, ".socket.sock")));
            socket.Send(Encoding.UTF8.GetBytes(request));
            using var answer = new MemoryStream();
            var buffer = new byte[16 * 1024];
            for (int got; (got = socket.Receive(buffer)) > 0;) answer.Write(buffer, 0, got);
            return Encoding.UTF8.GetString(answer.GetBuffer(), 0, (int)answer.Length).Trim();
        }
        catch (SocketException e) { throw new InvalidOperationException("Hyprland doesn't answer.", e); }
    }

    private JsonNode? AskJson(string request)
    {
        try { return JsonNode.Parse(Ask("j/" + request)); }
        catch (JsonException e) { throw new InvalidOperationException("Hyprland said something that makes no sense.", e); }
    }

    /// <summary>Has something made of an answer, whatever the version that gave it.</summary>
    private T Read<T>(string request, Func<JsonNode?, T> read)
    {
        var answer = AskJson(request);
        try { return read(answer); }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new InvalidOperationException("This version of Hyprland says things in a way Cloudive doesn't know. Look for a newer version of Cloudive.", e);
        }
    }

    /// <summary>What a workspace goes by. That's a number before 0.57, and since then what it calls an address, because some have no number.</summary>
    private static string Workspace(JsonNode? workspace) => (string?)workspace?["address"] ?? ((long?)workspace?["id"] is { } id and not 0 ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");

    /// <summary>Whether it takes its requests in Lua.</summary>
    private bool Lua => _lua ??= Ask("eval local cloudive = 1") == "ok";

    // ----- screens and windows

    public IReadOnlyList<Monitor> Monitors() => Read("monitors", ReadMonitors);

    internal static IReadOnlyList<Monitor> ReadMonitors(JsonNode? answer) => (answer as JsonArray ?? []).OfType<JsonObject>().Select(m =>
    {
        double scale = Math.Max(0.1, (double)m["scale"]!), wide = (int)m["width"]! / scale, tall = (int)m["height"]! / scale;
        var turned = (int)m["transform"]!;
        if (turned % 2 == 1) (wide, tall) = (tall, wide);
        var bounds = new Rectangle((int)m["x"]!, (int)m["y"]!, (int)Math.Round(wide), (int)Math.Round(tall));
        // How much is taken on the left, at the top, on the right and at the bottom.
        var taken = (m["reserved"] as JsonArray)?.Select(side => (int)side!).ToArray() is { Length: 4 } sides ? sides : [0, 0, 0, 0];
        return new Monitor((string)m["name"]!, bounds, scale, turned, (bool)m["focused"]!, Workspace(m["activeWorkspace"]), Workspace(m["specialWorkspace"]))
        {
            Usable = Rectangle.FromLTRB(bounds.Left + taken[0], bounds.Top + taken[1], bounds.Right - taken[2], bounds.Bottom - taken[3]),
        };
    }).ToList();

    public Px Cursor() => Read("cursorpos", at => new Px((int)at!["x"]!, (int)at["y"]!));

    /// <summary>The window that has the keyboard, if one has.</summary>
    public Client? Active() => Read("activewindow", answer => answer is JsonObject { Count: > 0 } window ? ReadClient(window) : null);

    public IReadOnlyList<Client> Clients() => Read("clients", answer => (answer as JsonArray ?? []).OfType<JsonObject>().Where(c => (bool)c["mapped"]! && !(bool)c["hidden"]!).Select(ReadClient).ToList());

    internal static Client ReadClient(JsonObject c) => new((string)c["address"]!, (string)c["class"]!, (string?)c["initialClass"] ?? "", (string)c["title"]!, (int)c["pid"]!,
        new Rectangle((int)c["at"]![0]!, (int)c["at"]![1]!, (int)c["size"]![0]!, (int)c["size"]![1]!), (bool)c["floating"]!, (bool)c["pinned"]!, (int)c["fullscreen"]! > 1, Workspace(c["workspace"]),
        (int)c["focusHistoryID"]!, (bool)c["xwayland"]!) { OverFullscreen = (bool?)c["allowedOverFullscreen"] };

    /// <summary>The window that a click there would land in. It leaves out bars and the like, which aren't windows to Hyprland.</summary>
    public Client? At(Px point) => At(point, Clients(), Monitors());

    internal static Client? At(Px point, IReadOnlyList<Client> clients, IReadOnlyList<Monitor> monitors)
    {
        if (monitors.FirstOrDefault(m => m.Bounds.Contains(point.X, point.Y)) is not { } monitor) return null;
        bool Special(Client c) => monitor.SpecialWorkspace.Length > 0 && c.Workspace == monitor.SpecialWorkspace;
        // One that floats over a full-screen window gets the click. Where Hyprland doesn't say, one of ours is taken to, because that's the one that mustn't be clicked.
        static int Height(Client c) => c.Floating && !c.Fullscreen ? c.OverFullscreen ?? c.Ours ? 3 : 1 : c.Fullscreen ? 2 : 0;
        // Hyprland lists them from the bottom to the top.
        return clients.Where(c => c.Bounds.Contains(point.X, point.Y) && (c.Pinned || c.Workspace == monitor.Workspace || Special(c))).Reverse()
            .OrderByDescending(c => c.Pinned).ThenByDescending(Special).ThenByDescending(Height).FirstOrDefault();
    }

    public bool Focus(string address) => Ask(Lua ? $"dispatch hl.dsp.focus({{ window = \"address:{address}\" }})" : $"dispatch focuswindow address:{address}") == "ok";

    /// <summary>
    /// Gives the keyboard back to the last window that wasn't Cloudive's, if one of ours has it. Cloudive's bar lets go of it by itself.
    /// One on a workspace that isn't showing is left alone, because Hyprland would go there.
    /// </summary>
    /// <returns>Whether Cloudive doesn't have it now.</returns>
    public bool Restore()
    {
        if (Active() is not { Ours: true }) return true;
        var showing = Monitors().SelectMany(m => new[] { m.Workspace, m.SpecialWorkspace }).ToHashSet();
        var others = Clients().Where(c => !c.Ours && showing.Contains(c.Workspace)).ToList();
        if ((others.Find(c => c.Address == _last) ?? others.MinBy(c => c.Recent)) is { } other) Focus(other.Address);
        return Active() is not { Ours: true };
    }

    /// <summary>Whether the lock screen is up.</summary>
    public bool Locked => Ask("j/locked").Contains("true");

    /// <summary>What another program shows on top of the windows at a spot, such as a panel, a launcher or a power menu.</summary>
    public Client? Over(Px point) => Read("layers", answer => ReadOver(answer, Monitors(), point));

    internal static Client? ReadOver(JsonNode? answer, IReadOnlyList<Monitor> monitors, Px point)
    {
        if (monitors.FirstOrDefault(m => m.Bounds.Contains(point.X, point.Y)) is not { } monitor || answer?[monitor.Name]?["levels"] is not JsonObject levels) return null;
        // The ones above windows are 2 and 3. The last in each is on top.
        return new[] { "3", "2" }.SelectMany(level => (levels[level] as JsonArray ?? []).OfType<JsonObject>().Reverse())
            .Select(l => new Client("", (string?)l["namespace"] ?? "", "", "", (int)l["pid"]!, new Rectangle((int)l["x"]!, (int)l["y"]!, (int)l["w"]!, (int)l["h"]!), true, true, false, "", 0, false))
            .FirstOrDefault(l => !l.Ours && l.Process > 0 && l.Bounds.Contains(point.X, point.Y));
    }

    // ----- shortcuts

    /// <summary>What all of Cloudive's shortcuts are marked with, so that ones left over from an earlier run can be told from the person's own.</summary>
    private const string Mark = "Cloudive: ";

    private sealed record Bound(uint Modifiers, string Key, string Submap, string Description);

    private IReadOnlyList<Bound> Binds() => Read("binds", answer => (answer as JsonArray ?? []).OfType<JsonObject>()
        .Select(b => new Bound((uint)b["modmask"]!, (string?)b["key"] ?? "", (string?)b["submap"] ?? "", (string?)b["description"] ?? "")).ToList());

    /// <summary>Has Hyprland tell us when some keys are pressed. Returns false if they already do something else.</summary>
    /// <param name="name">What we told the compositor this shortcut of ours is called.</param>
    /// <param name="shares">Whether the app that has the keyboard should get the keys as well.</param>
    public bool Bind(uint modifiers, string key, string name, bool shares = false)
    {
        var there = Binds().Where(b => b.Modifiers == modifiers && b.Submap.Length == 0 && b.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (there.Exists(b => !b.Description.StartsWith(Mark, StringComparison.Ordinal))) return false;
        // Left over from a time it was ended by force.
        if (there.Count > 0) Unbind(modifiers, key);
        return Ask(BindRequest(Lua, modifiers, key, name, shares)) == "ok";
    }

    internal static string BindRequest(bool lua, uint modifiers, string key, string name, bool shares) => lua
        ? $"eval hl.bind(\"{string.Join(" + ", [.. ModifierNames(modifiers), key])}\", hl.dsp.global(\"cloudive:{name}\"), {{ description = \"{Mark}{name}\"{(shares ? ", non_consuming = true, submap_universal = true" : "")} }})"
        : $"keyword bind{(shares ? "nu" : "")}d {string.Join(' ', ModifierNames(modifiers))},{key},{Mark}{name},global,cloudive:{name}";

    public void Unbind(uint modifiers, string key) => Ask(Lua
        ? $"eval hl.unbind(\"{string.Join(" + ", [.. ModifierNames(modifiers), key])}\")"
        : $"keyword unbind {string.Join(' ', ModifierNames(modifiers))},{key}");

    private static IEnumerable<string> ModifierNames(uint modifiers) =>
        new[] { (LinuxKeys.Shift, "SHIFT"), (LinuxKeys.Control, "CTRL"), (LinuxKeys.Alt, "ALT"), (LinuxKeys.Super, "SUPER") }.Where(m => (modifiers & m.Item1) != 0).Select(m => m.Item2);

    // ----- listening

    private async Task ListenAsync()
    {
        while (!_closed.IsCancellationRequested)
        {
            try
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(Path.Combine(_folder, ".socket2.sock")), _closed.Token);
                using var lines = new StreamReader(new NetworkStream(socket));
                while (await lines.ReadLineAsync(_closed.Token) is { } line) Hear(line);
            }
            catch (Exception e) when (e is SocketException or IOException) { }
            catch (OperationCanceledException) { return; }
            await Task.Delay(1000);
        }
    }

    private void Hear(string line)
    {
        if (line == "configreloaded>>")
        {
            _lua = null;
            Reloaded?.Invoke();
        }
        if (!line.StartsWith("activewindowv2>>", StringComparison.Ordinal) || line.Length <= 16) return;
        try { if (Active() is { Ours: false } window) _last = window.Address; }
        catch (InvalidOperationException) { }
    }

    public void Dispose() => _closed.Cancel();
}
