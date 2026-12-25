using System.Globalization;

namespace Cloudive.Agent;

/// <summary>Where the window of something that was opened has turned up.</summary>
internal enum Arrival { Here, OtherMonitor, NotYet }

/// <summary>Something that plays music or video, whether or not it's playing now.</summary>
internal interface IPlayer
{
    string App { get; }
    bool Playing { get; }
    /// <summary>What it's playing, and by whom, if it says.</summary>
    Task<string> TitleAsync();
    /// <param name="action">play, pause, next or previous.</param>
    /// <returns>Whether it took that.</returns>
    Task<bool> DoAsync(string action);
}

/// <summary>What <see cref="PcSystem"/> needs from Windows. Tests swap in a fake.</summary>
internal interface IPc
{
    /// <param name="fresh">Whether to look again, even if that was done a moment ago.</param>
    Task<IReadOnlyList<PcApp>> AppsAsync(bool fresh);
    Task<Arrival> OpenAsync(PcApp app, CancellationToken ct);
    Task<Arrival> OpenAsync(Uri link, CancellationToken ct);
    /// <summary>Null if there's nothing to play sound on.</summary>
    (int Percent, bool Muted)? Volume { get; set; }
    /// <summary>The one Windows would send the keyboard's play button to comes first.</summary>
    Task<IReadOnlyList<IPlayer>> PlayersAsync();
    /// <summary>Null if it has none.</summary>
    (int Percent, bool Charging)? Battery { get; }
}

/// <summary>Does what <see cref="PcTools"/> offers, by asking Windows rather than by using the mouse and keyboard.</summary>
internal sealed class PcSystem(IPc pc)
{
    /// <summary>What a tool that opens something is about to open, by the name it really has.</summary>
    /// <exception cref="ArgumentException">There's no such thing.</exception>
    public async Task<ActionTarget> InspectAsync(ComputerAction action)
    {
        if (action.Tool == PcTools.Link) return new ActionTarget("", PcTools.ReadLink(action.Input["address"]).AbsoluteUri);
        var app = await FindAsync(action.Input["name"]);
        return new ActionTarget(app.Program, app.Name);
    }

    /// <returns>What to tell the model.</returns>
    /// <exception cref="ArgumentException">It couldn't be done, and why.</exception>
    public async Task<string> UseAsync(ComputerAction action, CancellationToken ct)
    {
        if (action.Tool == PcTools.App)
        {
            var app = await FindAsync(action.Input["name"]);
            ct.ThrowIfCancellationRequested();
            return Say(app.Name, await pc.OpenAsync(app, ct));
        }
        if (action.Tool == PcTools.Link)
        {
            var link = PcTools.ReadLink(action.Input["address"]);
            return Say(link.Host, await pc.OpenAsync(link, ct));
        }
        if (action.Tool == PcTools.Volume) return ChangeVolume(action.Input["level"]);
        if (action.Tool == PcTools.Music) return await MusicAsync(action.Input["action"], ct);
        if (action.Tool == PcTools.Status) return await StatusAsync();
        throw new ArgumentException("This PC can't do that.");
    }

    private async Task<PcApp> FindAsync(string name)
    {
        try { return PcTools.Find(name, await pc.AppsAsync(fresh: false)); }
        // It may have been installed just now.
        catch (ArgumentException) { return PcTools.Find(name, await pc.AppsAsync(fresh: true)); }
    }

    private static string Say(string what, Arrival arrival) => arrival switch
    {
        Arrival.Here => $"Opened {what}. Its window is in front.",
        Arrival.OtherMonitor => $"Opened {what}, but its window is on another monitor, which isn't in your screenshots. It has the keyboard, so press super+shift+left to bring it over.",
        _ => $"Windows was asked to open {what}, but no new window has come to the front yet. It may still be starting, or have been in front already. Look at the screen before you try again.",
    };

    private string ChangeVolume(string level)
    {
        var (percent, muted) = pc.Volume ?? throw new ArgumentException("This PC has nothing to play sound on right now.");
        pc.Volume = PcTools.ReadVolume(level, percent, muted);
        return $"{Loudness()} Before, it was {percent}%{(muted ? " and muted" : "")}.";
    }

    private string Loudness() => pc.Volume is { } now ? $"The volume is {now.Percent}%{(now.Muted ? " and muted" : "")}." : "There's nothing to play sound on.";

    private async Task<string> MusicAsync(string action, CancellationToken ct)
    {
        var players = await pc.PlayersAsync();
        if (players.Count == 0) throw new ArgumentException("No app that plays music or video is ready for this. Open one and start it there.");
        var playing = players.FirstOrDefault(player => player.Playing);
        if (action == "pause" && playing is null) return "Nothing is playing.";
        if (action == "play" && playing is not null) return $"{playing.App} is already playing {await TitleOfAsync(playing)}.";

        var player = playing ?? players[0];
        ct.ThrowIfCancellationRequested();
        if (!await player.DoAsync(action)) throw new ArgumentException($"{player.App} didn't take that. Do it on the screen instead.");
        if (action is "next" or "previous")
        {
            // The new title takes a moment to arrive.
            await Task.Delay(700, ct);
            return $"{player.App} went to the {action} one. It now says {await TitleOfAsync(player)}.";
        }
        for (var tries = 0; tries < 15 && player.Playing != (action == "play"); tries++) await Task.Delay(100, ct);
        if (player.Playing != (action == "play")) throw new ArgumentException($"{player.App} was asked to {action}, but hasn't. Look at the screen.");
        if (action == "play") return $"{player.App} is playing {await TitleOfAsync(player)}.";
        var still = players.Where(other => other.Playing).Select(other => other.App).ToList();
        return $"Paused {player.App}." + (still.Count > 0 ? $" Still playing: {string.Join(", ", still)}." : "");
    }

    private static async Task<string> TitleOfAsync(IPlayer player) => await player.TitleAsync() is { Length: > 0 } title ? $"\"{PcTools.Shorten(title)}\"" : "something";

    private async Task<string> StatusAsync()
    {
        var lines = new List<string>
        {
            $"Now: {DateTime.Now.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)}",
            pc.Battery is { } battery ? $"Battery: {battery.Percent}%{(battery.Charging ? ", plugged in" : "")}" : "Battery: none",
            Loudness(),
        };
        foreach (var player in await pc.PlayersAsync()) lines.Add($"{player.App}: {(player.Playing ? "playing" : "paused,")} {await TitleOfAsync(player)}");
        if (lines.Count == 3) lines.Add("Nothing is playing.");
        return string.Join("\n", lines);
    }
}
