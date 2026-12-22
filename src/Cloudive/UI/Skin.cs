using System.Windows;
using Microsoft.Win32;

namespace Cloudive.UI;

public enum Appearance { Windows, Light, Dark }

/// <summary>Switches every window between day and night, straight away.</summary>
internal static class Skin
{
    private static Appearance _chosen;
    private static bool _dark, _watching;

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
                if (e.Category == UserPreferenceCategory.General) Application.Current?.Dispatcher.InvokeAsync(Update);
            };
        }
        Update();
    }

    private static void Update()
    {
        var dark = _chosen == Appearance.Dark || (_chosen == Appearance.Windows && WindowsIsDark());
        if (dark == _dark) return;
        _dark = dark;
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Cloudive;component/UI/{(dark ? "Night" : "Day")}.xaml"),
        };
        Changed?.Invoke();
    }

    private static bool WindowsIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
}
