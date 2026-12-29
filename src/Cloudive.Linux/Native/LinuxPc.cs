using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Cloudive.Agent;
using GException = GLib.GException;

namespace Cloudive.Native;

/// <summary>The parts of the system behind <see cref="PcTools"/>: its apps, the volume, and whatever is playing.</summary>
/// <param name="follow">Called with the monitor that something was opened on.</param>
internal sealed partial class LinuxPc(Hyprland hyprland, Action<string> follow) : IPc
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10), Arrives = TimeSpan.FromSeconds(8), Reused = TimeSpan.FromSeconds(1.5);

    private (IReadOnlyList<DesktopApp> Apps, DateTime At) _known = ([], default);

    // ----- apps and pages

    public async Task<IReadOnlyList<PcApp>> AppsAsync(bool fresh)
    {
        if (DateTime.UtcNow - _known.At > (fresh ? TimeSpan.FromSeconds(5) : Fresh))
            _known = (await Task.Run(() => DesktopApps.Read(DesktopApps.Folders(), Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "Hyprland", CultureInfo.CurrentUICulture)), DateTime.UtcNow);
        return _known.Apps.Select(app => new PcApp(app.Name, app.File, app.Program)).ToList();
    }

    public Task<Arrival> OpenAsync(PcApp app, CancellationToken ct) => _known.Apps.FirstOrDefault(known => known.File == app.Id) is { } found
        ? StartAsync("gio", ["launch", found.File], window => DesktopApps.Owns(found, window.Class) || DesktopApps.Owns(found, window.FirstClass), ct)
        : throw new ArgumentException("That app isn't there any more.");

    public Task<Arrival> OpenAsync(Uri link, CancellationToken ct) => link.Scheme is "http" or "https" ? OpenPageAsync(link, ct) : throw new ArgumentException("That isn't a web page.");

    private async Task<Arrival> OpenPageAsync(Uri link, CancellationToken ct)
    {
        await AppsAsync(fresh: false);
        var id = await Programs.AskAsync("xdg-settings", "get", "default-web-browser");
        var browser = _known.Apps.FirstOrDefault(app => app.Id == id);
        return await StartAsync("xdg-open", [link.AbsoluteUri], window => browser is not null && (DesktopApps.Owns(browser, window.Class) || DesktopApps.Owns(browser, window.FirstClass)), ct);
    }

    /// <param name="owns">Whether a window belongs to what's being opened.</param>
    private async Task<Arrival> StartAsync(string program, string[] arguments, Func<Client, bool> owns, CancellationToken ct)
    {
        try
        {
            var before = hyprland.Clients().ToDictionary(window => window.Address);
            var front = hyprland.Active();
            ct.ThrowIfCancellationRequested();
            var launch = Programs.LaunchAsync(program, arguments);
            for (var clock = Stopwatch.StartNew(); clock.Elapsed < Arrives; await Task.Delay(100, ct))
            {
                if (launch.IsCompleted && !await launch) throw new ArgumentException("The PC couldn't open that. Look for another way, or ask the user.");
                var now = hyprland.Clients().Where(window => !window.Ours).ToList();
                var opened = now.Where(window => !before.ContainsKey(window.Address)).OrderByDescending(owns).FirstOrDefault()
                    // A page got a tab in a browser that's already open.
                    ?? now.Where(owns).FirstOrDefault(window => before.TryGetValue(window.Address, out var was) && was.Title != window.Title)
                    // Many apps only ever have one window. Hyprland doesn't bring that to the front by itself.
                    ?? (clock.Elapsed > Reused ? now.Where(owns).OrderBy(window => window.Recent).FirstOrDefault() : null);
                if (opened is null) continue;
                if (hyprland.Active()?.Address != opened.Address || opened.Address == front?.Address) hyprland.Focus(opened.Address);
                // It may still be on its way to where it's going to be.
                await Task.Delay(350, ct);
                if (hyprland.Active() is not { } active || active.Address != opened.Address) return Arrival.NotYet;
                if (hyprland.Monitors().FirstOrDefault(monitor => monitor.Workspace == active.Workspace || monitor.SpecialWorkspace == active.Workspace) is { } monitor) follow(monitor.Name);
                return Arrival.Here;
            }
            return Arrival.NotYet;
        }
        catch (InvalidOperationException e) { throw new ArgumentException(e.Message, e); }
    }

    // ----- sound

    [GeneratedRegex(@"(\d+)%")] private static partial Regex Percent();

    public (int Percent, bool Muted)? Volume
    {
        get => ReadVolume(Programs.Ask("pactl", "get-sink-volume", "@DEFAULT_SINK@"), Programs.Ask("pactl", "get-sink-mute", "@DEFAULT_SINK@"));
        set
        {
            if (value is not { } wanted || Volume is not { } now) return;
            if (wanted.Percent != now.Percent) Programs.Ask("pactl", "set-sink-volume", "@DEFAULT_SINK@", $"{wanted.Percent}%");
            if (wanted.Muted != now.Muted) Programs.Ask("pactl", "set-sink-mute", "@DEFAULT_SINK@", wanted.Muted ? "1" : "0");
        }
    }

    internal static (int, bool)? ReadVolume(string? volume, string? mute) =>
        volume is not null && Percent().Matches(volume) is { Count: > 0 } sides ? (sides.Max(side => int.Parse(side.Groups[1].Value, CultureInfo.InvariantCulture)), mute?.Contains("yes") == true) : null;

    private const string PlayerPrefix = "org.mpris.MediaPlayer2.", PlayerPath = "/org/mpris/MediaPlayer2", PlayerKind = "org.mpris.MediaPlayer2.Player";

    public Task<IReadOnlyList<IPlayer>> PlayersAsync() => Task.Run<IReadOnlyList<IPlayer>>(() =>
    {
        try
        {
            var bus = Bus.Session;
            var names = bus.Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "ListNames")?.At(0).All().Select(name => name.Text()) ?? [];
            // playerctld only stands in for whichever of the others was last used.
            return names.Where(name => name.StartsWith(PlayerPrefix, StringComparison.Ordinal) && !name.EndsWith(".playerctld", StringComparison.Ordinal))
                .Select(name => new Player(bus, name)).OrderByDescending(player => player.State == "Playing").ThenByDescending(player => player.State == "Paused").ToList<IPlayer>();
        }
        catch (GException) { return []; }
    });

    private sealed class Player(Gio.DBusConnection bus, string name) : IPlayer
    {
        public string App { get; } = bus.Get(name, PlayerPath, "org.mpris.MediaPlayer2", "Identity")?.Text() is { Length: > 0 } called ? called : name[PlayerPrefix.Length..];

        public string State => bus.Get(name, PlayerPath, PlayerKind, "PlaybackStatus")?.Text() ?? "";
        public bool Playing => State == "Playing";

        public Task<string> TitleAsync() => Task.Run(() =>
        {
            var about = bus.Get(name, PlayerPath, PlayerKind, "Metadata")?.All().ToDictionary(entry => entry.At(0).Text(), entry => entry.At(1).GetVariant()) ?? [];
            var title = about.TryGetValue("xesam:title", out var t) ? t.Text() : "";
            var artist = about.TryGetValue("xesam:artist", out var a) && a.GetTypeString() == "as" ? string.Join(", ", a.All().Select(one => one.Text())) : "";
            return string.IsNullOrWhiteSpace(artist) ? title : $"{title}, by {artist}";
        });

        public Task<bool> DoAsync(string action) => Task.Run(() =>
            bus.Call(name, PlayerPath, PlayerKind, action switch { "play" => "Play", "pause" => "Pause", "next" => "Next", _ => "Previous" }) is not null);
    }

    // ----- the rest

    public (int Percent, bool Charging)? Battery => ReadBattery("/sys/class/power_supply");

    internal static (int, bool)? ReadBattery(string folder)
    {
        static string Read(string supply, string what)
        {
            try { return File.ReadAllText(Path.Combine(supply, what)).Trim(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
        }
        if (!Directory.Exists(folder)) return null;
        // A wireless mouse's battery is listed here too.
        var battery = Directory.GetDirectories(folder).FirstOrDefault(supply => Read(supply, "type") == "Battery" && Read(supply, "scope") != "Device");
        return battery is not null && int.TryParse(Read(battery, "capacity"), out var percent) ? (percent, Read(battery, "status") != "Discharging") : null;
    }
}
