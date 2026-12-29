using System.Collections.Concurrent;

namespace Cloudive.Native;

/// <summary>
/// Shortcuts that work in any app. Cloudive tells the compositor what it has, and Hyprland what keys they go with. The person can
/// also do the second themselves, by binding keys to cloudive:talk and cloudive:type in their Hyprland settings.
/// </summary>
internal sealed class Shortcuts : IDisposable
{
    private readonly Wayland _wayland;
    private readonly Hyprland _hyprland;
    private readonly uint _manager;
    private readonly ConcurrentDictionary<string, (uint Modifiers, string Key, bool Shares)> _bound = new();

    public Shortcuts(Wayland wayland, Hyprland hyprland)
    {
        (_wayland, _hyprland) = (wayland, hyprland);
        _manager = wayland.Bind("hyprland_global_shortcuts_manager_v1", 1);
        hyprland.Reloaded += () =>
        {
            foreach (var (name, keys) in _bound) try { hyprland.Bind(keys.Modifiers, keys.Key, name, keys.Shares); } catch (InvalidOperationException) { }
        };
    }

    /// <param name="pressed">Called on the thread that reads from the compositor, so it mustn't take long.</param>
    public void Add(string name, string description, Action pressed)
    {
        // The app's own name comes second, though Hyprland has it first everywhere else.
        _wayland.Create(_manager, 0, (request, id) => request.Add(id).Add(name).Add("cloudive").Add(description).Add(""), (code, _) => { if (code == 0) pressed(); });
    }

    /// <summary>Returns false if those keys already do something else.</summary>
    /// <param name="shares">Whether the app that has the keyboard should get the keys as well.</param>
    public bool Set(string name, uint modifiers, ushort key, bool shares = false)
    {
        Clear(name);
        if (LinuxKeys.Name(key) is not { } called || !_hyprland.Bind(modifiers, called, name, shares)) return false;
        _bound[name] = (modifiers, called, shares);
        return true;
    }

    public void Clear(string name)
    {
        if (_bound.TryRemove(name, out var keys)) _hyprland.Unbind(keys.Modifiers, keys.Key);
    }

    public void Dispose()
    {
        foreach (var name in _bound.Keys)
            try { Clear(name); }
            // Hyprland is closing too.
            catch (InvalidOperationException) { }
    }
}
