using Cloudive.Native;

namespace Cloudive;

/// <summary>
/// Whether Cloudive opens when the person signs in. That's a small file that desktops look for. Hyprland by itself doesn't, only
/// when it's started through uwsm. Otherwise there's a line to add to its settings, which are the person's to edit.
/// </summary>
/// <param name="folder">Where those files go.</param>
internal sealed class Startup(string folder)
{
    /// <summary>What to add to the settings, by whether those are in Lua.</summary>
    public const string Line = "exec-once = cloudive background", LuaLine = "hl.on(\"hyprland.start\", function() hl.exec_cmd(\"cloudive background\") end)";

    public static Startup OfDesktop => new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "autostart"));

    private string File => Path.Combine(folder, "cloudive.desktop");

    /// <summary>Whether this desktop looks for such files.</summary>
    public static bool Works => Programs.Ask("systemctl", "--user", "is-active", "graphical-session.target") == "active";

    public bool On => System.IO.File.Exists(File);

    /// <exception cref="UnauthorizedAccessException">It isn't allowed. An <see cref="IOException"/> can mean the same.</exception>
    public void Set(bool on)
    {
        if (!on)
        {
            if (On) System.IO.File.Delete(File);
            return;
        }
        Directory.CreateDirectory(folder);
        System.IO.File.WriteAllText(File, "[Desktop Entry]\nType=Application\nName=Cloudive\nComment=Tell your PC what to do\nTryExec=cloudive\nExec=cloudive background\nIcon=cloudive\nTerminal=false\n");
    }
}
