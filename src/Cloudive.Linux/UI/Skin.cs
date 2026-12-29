using Cloudive.Native;

namespace Cloudive.UI;

public enum Appearance { System, Light, Dark }

/// <summary>A color, with each part from 0 to 1.</summary>
internal readonly record struct Tone(double R, double G, double B, double A = 1)
{
    public static implicit operator Tone(uint rgb) => new((rgb >> 16 & 255) / 255.0, (rgb >> 8 & 255) / 255.0, (rgb & 255) / 255.0);
    public Tone At(double alpha) => this with { A = alpha };
    public void Use(Cairo.Context on, double alpha = 1) => on.SetSourceRgba(R, G, B, A * alpha);
}

/// <summary>The same colors as the Windows app's Day.xaml and Night.xaml.</summary>
internal sealed record Palette(bool Night, uint Surface, uint Haze, uint SurfaceHover, uint Line, uint FieldLine, uint Text, uint TextQuiet, uint Sky, uint SkyBright, uint OnSky, uint Sun, uint SunDeep, uint Coral, uint OnCoral,
    uint FarCloud, uint[] CloudBody, uint[] CloudIcon, uint[] SkyBand)
{
    /// <summary>White clouds, blue sky and dark blue writing. The sun marks what needs the person.</summary>
    public static readonly Palette Day = new(false, 0xFFFFFF, 0xE6F2FB, 0xD9EBF8, 0xC6DCEC, 0x7896AD, 0x12324A, 0x46657D, 0x0A78C2, 0x38AEF2, 0xFFFFFF, 0xFBB324, 0xD98200, 0xD63B4F, 0xFFFFFF,
        0xFFFFFF, [0xFFFFFF, 0xFAFDFF, 0xDDEEFA], [0x5CC4FA, 0x1B8FDD], [0x0A78C2, 0x2C9BE3, 0x7CC6F3]);
    /// <summary>Moonlit clouds in a dark sky. The moon takes the sun's place.</summary>
    public static readonly Palette Dark = new(true, 0x1D2D45, 0x101B2D, 0x34496A, 0x3C5373, 0x6F8BAC, 0xEAF2FB, 0xAFC2D8, 0x57BCF6, 0x57BCF6, 0x06202F, 0xFFDD85, 0xF2B544, 0xFF8093, 0x3A0711,
        0x7F9FC8, [0x3A5070, 0x2B3E5A, 0x1A2A42], [0xD8E9FA, 0x7FB4E2], [0x0A1428, 0x142A4E, 0x27497A]);

    /// <summary>The same, by name, for the style sheets.</summary>
    public string Definitions => string.Concat(new (string, uint)[]
    {
        ("surface", Surface), ("haze", Haze), ("surface_hover", SurfaceHover), ("line", Line), ("field_line", FieldLine), ("text", Text), ("text_quiet", TextQuiet), ("sky", Sky), ("sky_bright", SkyBright), ("on_sky", OnSky),
        ("sun_deep", SunDeep), ("coral", Coral), ("on_coral", OnCoral), ("cloud_top", CloudBody[0]), ("cloud_middle", CloudBody[1]), ("cloud_bottom", CloudBody[2]),
    }.Select(color => $"@define-color {color.Item1} #{color.Item2:X6};\n"));
}

/// <summary>Switches everything between day and night, straight away, and between sizes.</summary>
internal static class Skin
{
    private const string Portal = "org.freedesktop.portal.Desktop", PortalPath = "/org/freedesktop/portal/desktop", PortalSettings = "org.freedesktop.portal.Settings";

    private static readonly Gtk.CssProvider Colors = Gtk.CssProvider.New();
    private static Appearance _chosen;
    private static int _size;
    private static bool _watching, _systemDark;

    public static Palette Now { get; private set; } = Palette.Day;

    /// <summary>Raised after the colors have changed, for what is drawn by hand.</summary>
    public static event Action? Changed;

    /// <param name="size">How big the bar and the captions are, as a percentage.</param>
    public static void Apply(Appearance appearance, int size)
    {
        (_chosen, _size) = (appearance, size);
        if (!_watching)
        {
            _watching = true;
            Gtk.StyleContext.AddProviderForDisplay(Gdk.Display.GetDefault()!, Colors, 800);
            _ = WatchAsync();
        }
        Update();
    }

    private static void Update()
    {
        Now = _chosen == Appearance.Dark || _chosen == Appearance.System && _systemDark ? Palette.Dark : Palette.Day;
        if (Gtk.Settings.GetDefault() is { } settings) settings.GtkApplicationPreferDarkTheme = Now.Night;
        Colors.LoadFromString(Now.Definitions + Sheet("bar.css", _size / 100.0) + Sheet("windows.css", 1));
        Changed?.Invoke();
    }

    /// <summary>A style sheet, with everything in it that's measured in px made larger or smaller.</summary>
    internal static string Sheet(string name, double scale)
    {
        using var file = new StreamReader(typeof(Skin).Assembly.GetManifestResourceStream(name)!);
        var text = file.ReadToEnd();
        return scale == 1 ? text : System.Text.RegularExpressions.Regex.Replace(text, @"(?<![\w.])(\d+(?:\.\d+)?)px", m =>
            FormattableString.Invariant($"{double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * scale:0.##}px"));
    }

    /// <summary>Finds out whether the rest of the desktop is dark, and keeps up with that.</summary>
    private static async Task WatchAsync()
    {
        async Task LookAsync()
        {
            var dark = await Task.Run(() =>
            {
                try
                {
                    var answer = Bus.Session.Call(Portal, PortalPath, PortalSettings, "Read", GLib.Variant.NewString("org.freedesktop.appearance"), GLib.Variant.NewString("color-scheme"))?.At(0);
                    while (answer?.GetTypeString() == "v") answer = answer.GetVariant();
                    if (answer?.GetTypeString() == "u" && answer.GetUint32() != 0) return answer.GetUint32() == 1;
                }
                catch (GLib.GException) { }
                // Not every Hyprland desktop has something that answers that.
                return (Programs.Ask("gsettings", "get", "org.gnome.desktop.interface", "color-scheme") ?? "").Contains("dark");
            });
            if (dark == _systemDark) return;
            _systemDark = dark;
            Update();
        }
        await LookAsync();
        try { Bus.Session.Listen(null, PortalSettings, "SettingChanged", PortalPath, "org.freedesktop.appearance", (_, _, _) => _ = LookAsync()); }
        catch (GLib.GException) { }
    }
}
