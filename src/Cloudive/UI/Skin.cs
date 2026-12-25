using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Cloudive.UI;

public enum Appearance { Windows, Light, Dark }

/// <summary>Switches every window between day and night, straight away, and to the person's own colors if they use a contrast theme.</summary>
internal static class Skin
{
    private enum Look { Day, Night, Contrast }

    private static Appearance _chosen;
    private static Look _look;
    private static bool _watching;

    /// <summary>Raised after the colors have changed, for what can't refer to them itself.</summary>
    public static event Action? Changed;

    public static void Apply(Appearance appearance)
    {
        _chosen = appearance;
        if (!_watching)
        {
            _watching = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                // Later, because WPF has to notice the new colors first.
                if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color)
                    Application.Current?.Dispatcher.InvokeAsync(Update, DispatcherPriority.Background);
            };
        }
        Update();
    }

    private static void Update()
    {
        var look = SystemParameters.HighContrast ? Look.Contrast
            : _chosen == Appearance.Dark || (_chosen == Appearance.Windows && WindowsIsDark()) ? Look.Night : Look.Day;
        // One contrast theme can be swapped for another.
        if (look == _look && look != Look.Contrast) return;
        _look = look;
        Use(look == Look.Contrast ? Contrast(SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor, SystemColors.HotTrackColor)
            : Load(look == Look.Night ? "Night" : "Day"));
    }

    internal static void Use(ResourceDictionary colors)
    {
        Application.Current.Resources.MergedDictionaries[0] = colors;
        Changed?.Invoke();
    }

    internal static ResourceDictionary Load(string name) => new() { Source = new Uri($"pack://application:,,,/Cloudive;component/UI/{name}.xaml") };

    /// <summary>The night, with only the colors the person picked for what has to be read or found. What's left is decoration on a dark sky.</summary>
    internal static ResourceDictionary Contrast(Color window, Color text, Color highlight, Color highlightText, Color link)
    {
        var colors = Load("Night");
        void Set(Color color, params object[] keys)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            foreach (var key in keys) colors[key] = brush;
        }
        Set(window, "Surface", "Haze", "CloudBody", "OnCoral");
        Set(text, "Text", "TextQuiet", "Line", "FieldLine", "Divider", "Coral");
        Set(highlight, "Sky", "SkyBright", "CloudIcon", SystemColors.HighlightBrushKey);
        Set(highlightText, "OnSky");
        Set(link, "Sun", "SunDeep");
        // Buttons have no outline, so they need to stand out from what's behind them while their words stay easy to read.
        Set(Color.FromRgb(Mix(window.R, text.R), Mix(window.G, text.G), Mix(window.B, text.B)), "SurfaceHover");
        return colors;
        static byte Mix(byte from, byte to) => (byte)(from + (to - from) * 0.22);
    }

    private static bool WindowsIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
}
