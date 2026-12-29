using System.Globalization;
using System.Runtime.InteropServices;
using Cloudive.Native;
using Cloudive.UI;

namespace Cloudive;

internal static class Program
{
    private const string Help = """
        Usage: cloudive [command]

        Without a command, it opens the bar. If Cloudive is already running, these go to that copy.

          talk         open the bar listening, or hide it
          type         open the bar to type in, or hide it
          stop         stop what it's doing
          new          start a new task
          history      open the history
          settings     open the settings
          background   start without showing anything
          quit         quit

        To bind keys yourself, in hyprland.conf:
          bind = SUPER, A, exec, cloudive talk
        or in hyprland.lua:
          hl.bind("SUPER + A", hl.dsp.exec_cmd("cloudive talk"))
        """;

    private static int Main(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "--help" or "-h" or "help":
                Console.WriteLine(Help);
                return 0;
            case "--version":
                Console.WriteLine(typeof(Program).Assembly.GetName().Version!.ToString(3));
                return 0;
        }
        if (Hyprland.Folder is not { } hyprland) return Refuse("Cloudive for Linux needs Hyprland. It can't see the screen or use the mouse under other desktops, such as GNOME.");
        if (!Layer.Load()) return Refuse("Cloudive needs the package libgtk4-layer-shell0. Install it with: sudo apt install libgtk4-layer-shell0");

        // Without a language set, the PC speaks English. Speech recognition would otherwise take much longer, to find out which it is.
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "iv") CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = new CultureInfo("en");
        // On a new account these may not be there yet, and .NET then gives no answer when it's asked where they are.
        foreach (var folder in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }) Environment.GetFolderPath(folder, Environment.SpecialFolderOption.Create);
        Gtk.Module.Initialize();
        // The library in between would otherwise end Cloudive over any mistake in answering a click.
        GLib.UnhandledException.SetHandler(e => Console.Error.WriteLine(e));
        var id = AppSettings.InstanceName == "Cloudive" ? "app.cloudive.Cloudive" : $"app.cloudive.{AppSettings.InstanceName.Replace('-', '_')}";
        var application = Gtk.Application.New(id, Gio.ApplicationFlags.HandlesCommandLine);
        App? app = null;
        application.OnStartup += (_, _) =>
        {
            // It stays without a window.
            application.Hold();
            try { app = new App(application, hyprland); }
            catch (Exception e) when (e is WaylandException or InvalidOperationException)
            {
                Refuse(e.Message);
                application.Quit();
            }
        };
        application.OnCommandLine += (_, about) =>
        {
            var command = about.CommandLine.GetArguments(out int _).Skip(1).FirstOrDefault() ?? "";
            var status = app is null ? 1 : app.Do(command) ? 0 : 2;
            if (status == 2) about.CommandLine.PrinterrLiteral($"There's no such command: {command}\n\n{Help}\n");
            about.CommandLine.SetExitStatus(status);
            // The other copy waits for this. Otherwise it would for as long as .NET keeps the object around.
            about.CommandLine.Done();
            return status;
        };
        application.OnShutdown += (_, _) => app?.Dispose();
        // Ended from outside, such as when signing out. Its shortcuts have to go, or their keys would do nothing at all from then on.
        void End(PosixSignalContext signal)
        {
            signal.Cancel = true;
            Ui.Post(application.Quit);
        }
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, End);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, End);
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, End);
        return application.RunWithSynchronizationContext(["cloudive", .. args]);
    }

    /// <summary>Says what's wrong where it can be seen, also if it wasn't started from a terminal.</summary>
    private static int Refuse(string why)
    {
        Console.Error.WriteLine(why);
        if (Programs.Has("notify-send")) Programs.Ask("notify-send", "--app-name=Cloudive", "--icon=cloudive", "Cloudive can't start", why);
        return 1;
    }
}
