using System.Text;
using Android.AccessibilityServices;
using Android.Content.PM;
using Android.Views.Accessibility;
using Cloudive.Native;
using Rect = Android.Graphics.Rect;
using Rectangle = System.Drawing.Rectangle;

namespace Cloudive.Phone;

/// <summary>Asks Android what is on the screen: which app is in front, and what the thing at a position is called.</summary>
internal sealed class ScreenReader(AccessibilityService service)
{
    // An app can put any number of things on its screen, and each one takes time to ask about.
    private const int MostNodes = 2500;
    // One that took too long may still be at it when the next question comes.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _names = new();

    public string FrontPackage => service.RootInActiveWindow?.PackageName ?? "";

    /// <summary>Whether an app is in front with something on its screen.</summary>
    public bool Showing(string package)
    {
        if (service.RootInActiveWindow is not { } root || root.PackageName != package) return false;
        var budget = 60;
        return HasWords(root);

        bool HasWords(AccessibilityNodeInfo node)
        {
            if (budget-- <= 0) return true;
            if (node.Text is { Length: > 0 } || node.ContentDescription is { Length: > 0 }) return true;
            for (var i = 0; i < node.ChildCount; i++)
                if (node.GetChild(i) is { } child && HasWords(child)) return true;
            return false;
        }
    }

    /// <summary>The name of the app in front, as it appears under its icon.</summary>
    public string FrontApp()
    {
        var package = FrontPackage;
        if (package.Length == 0) return "";
        if (_names.TryGetValue(package, out var known)) return known;
        var name = package;
        try
        {
            var manager = service.PackageManager!;
            name = manager.GetApplicationInfo(package, (PackageInfoFlags)0).LoadLabel(manager) ?? package;
        }
        catch (PackageManager.NameNotFoundException) { }
        return _names[package] = name;
    }

    /// <summary>Where the on-screen keyboard starts, if it's open.</summary>
    public int? KeyboardTop()
    {
        if (service.Windows?.FirstOrDefault(window => window.Type == AccessibilityWindowType.InputMethod) is not { } keyboard) return null;
        var bounds = new Rect();
        keyboard.GetBoundsInScreen(bounds);
        return bounds.Height() > 0 ? bounds.Top : null;
    }

    /// <summary>The text field that typing would go into.</summary>
    public AccessibilityNodeInfo? FocusedField()
    {
        if (service.FindFocus(NodeFocus.Input) is { Editable: true } field) return field;
        // Browsers don't answer that about the pages in them, so look for it.
        var budget = MostNodes;
        return service.RootInActiveWindow is { } root ? Search(root) : null;

        AccessibilityNodeInfo? Search(AccessibilityNodeInfo node)
        {
            if (budget-- <= 0) return null;
            if (node is { Focused: true, Editable: true }) return node;
            for (var i = 0; i < node.ChildCount; i++)
                if (node.GetChild(i) is { } child && Search(child) is { } found) return found;
            return null;
        }
    }

    /// <summary>What the button at a position is called, or an empty string if nothing there has a name. It's null when what's there hasn't been described yet, which browsers only start on once they're asked.</summary>
    /// <param name="slidersOnly">Only counts things that are meant to be slid, because swiping over anything else just scrolls.</param>
    public string? NameAt(Px at, bool slidersOnly = false)
    {
        // The first is the one on top.
        foreach (var window in service.Windows ?? [])
        {
            if (window.Type == AccessibilityWindowType.AccessibilityOverlay) continue;
            var bounds = new Rect();
            window.GetBoundsInScreen(bounds);
            if (!bounds.Contains(at.X, at.Y) || window.Root is not { } root) continue;

            AccessibilityNodeInfo? deepest = null, button = null;
            var budget = MostNodes;
            Descend(root);
            if (button is null && deepest is { ChildCount: 0 } box && box.ClassName is "android.widget.FrameLayout" or "android.webkit.WebView")
            {
                // A container with nothing in it, taking up much of the screen, is a page that's still to be described.
                box.GetBoundsInScreen(bounds);
                var size = (long)bounds.Width() * bounds.Height();
                window.GetBoundsInScreen(bounds);
                if (size * 4 > (long)bounds.Width() * bounds.Height()) return null;
            }
            // What's written in a text field says nothing about what tapping it does.
            var name = (button ?? deepest) is { Editable: true } ? "" : Name(button ?? deepest);
            if (!slidersOnly) return name;
            var kind = (button ?? deepest)?.ClassName ?? "";
            return kind.Contains("SeekBar") || kind.Contains("Slider") || name.Contains("slide", StringComparison.OrdinalIgnoreCase) || name.Contains("swipe", StringComparison.OrdinalIgnoreCase) ? name : "";

            bool Descend(AccessibilityNodeInfo node)
            {
                if (budget-- <= 0 || !node.VisibleToUser) return false;
                node.GetBoundsInScreen(bounds);
                var here = bounds.Contains(at.X, at.Y);
                // Children can stick out of what they're in, but only the window's own edges are sure to hold.
                if (!here && node.ChildCount == 0) return false;
                var clickable = node.Clickable;
                var found = false;
                // Later ones are drawn over earlier ones.
                for (var i = node.ChildCount - 1; i >= 0 && !found; i--)
                    if (node.GetChild(i) is { } child) found = Descend(child);
                if (!found && here) (deepest, found) = (node, true);
                if (found && clickable && here) button ??= node;
                return found;
            }
        }
        return "";
    }

    /// <summary>The app in front, if it takes up the whole screen by itself.</summary>
    public int? WholeWindow(Rectangle screen)
    {
        var windows = (service.Windows ?? []).Where(w => w.Type is AccessibilityWindowType.Application or AccessibilityWindowType.InputMethod).ToList();
        if (windows.Count != 1 || windows[0].Type != AccessibilityWindowType.Application) return null;
        var bounds = new Rect();
        windows[0].GetBoundsInScreen(bounds);
        return bounds.Width() == screen.Width && bounds.Height() == screen.Height ? windows[0].Id : null;
    }

    /// <summary>Everything on the screen that could be picked out. Has to be asked for while nothing covers it, or Android leaves it out.</summary>
    public ScreenMap Map(Rectangle screen)
    {
        var things = new List<ScreenThing>();
        var bounds = new Rect();
        var budget = MostNodes;
        var app = "";
        foreach (var window in service.Windows ?? [])
        {
            if (window.Type == AccessibilityWindowType.AccessibilityOverlay || window.Root is not { } root) continue;
            if (app.Length == 0 && window.Type == AccessibilityWindowType.Application) app = root.PackageName ?? "";
            Descend(root);
        }
        return new ScreenMap(things, app);

        void Descend(AccessibilityNodeInfo node)
        {
            if (budget-- <= 0 || !node.VisibleToUser) return;
            node.GetBoundsInScreen(bounds);
            var box = Rectangle.Intersect(screen, Rectangle.FromLTRB(bounds.Left, bounds.Top, Math.Max(bounds.Left, bounds.Right), Math.Max(bounds.Top, bounds.Bottom)));
            var text = node.Password ? "" : node.Text?.Trim() ?? "";
            // The rest only holds other things.
            if (!box.IsEmpty && (text.Length > 0 || node.Clickable || node.ChildCount == 0 || node.ContentDescription is { Length: > 0 })) things.Add(new ScreenThing(box, text));
            for (var i = 0; i < node.ChildCount; i++) if (node.GetChild(i) is { } child) Descend(child);
        }
    }

    private static string Name(AccessibilityNodeInfo? node)
    {
        if (node is null) return "";
        if (Own(node) is { Length: > 0 } own) return own;
        // The words are often in a label inside the button.
        var words = new StringBuilder();
        var budget = 30;
        Gather(node);
        return words.ToString().Trim();

        static string Own(AccessibilityNodeInfo node) =>
            (node.ContentDescription is { Length: > 0 } described ? described : node.Password ? "" : node.Text ?? "").Trim();

        void Gather(AccessibilityNodeInfo parent)
        {
            for (var i = 0; i < parent.ChildCount && budget-- > 0 && words.Length < 200; i++)
            {
                if (parent.GetChild(i) is not { } child) continue;
                if (Own(child) is { Length: > 0 } text) words.Append(text).Append(' ');
                else Gather(child);
            }
        }
    }
}

/// <param name="Text">What's written in it, if anything.</param>
internal sealed record ScreenThing(Rectangle Box, string Text);

/// <summary>What was where on the screen when it was frozen.</summary>
/// <param name="app">The app in front, if there was one.</param>
internal sealed class ScreenMap(IReadOnlyList<ScreenThing> things, string app = "")
{
    public static readonly ScreenMap Empty = new([]);
    public string App => app;

    /// <summary>The smallest thing at a place, and nothing so large that it's really the page.</summary>
    public Rectangle? BoxAt(Px at, Rectangle screen) => things.Select(t => t.Box)
        .Where(box => box.Contains(at.X, at.Y) && box is { Width: > 20, Height: > 20 } && Size(box) * 3 < Size(screen))
        .OrderBy(Size).Select(box => (Rectangle?)box).FirstOrDefault();

    /// <summary>What's written in an area, from the top down.</summary>
    public string TextIn(Rectangle area) => string.Join("\n", things
        .Where(t => t.Text.Length > 0 && Mostly(t.Box, area)).OrderBy(t => t.Box.Top / 12).ThenBy(t => t.Box.Left).Select(t => t.Text).Distinct());

    /// <summary>Whether it's more than brushed past, or is a long text that the area is a part of.</summary>
    private static bool Mostly(Rectangle box, Rectangle area)
    {
        var within = Size(Rectangle.Intersect(box, area));
        return within * 2 >= Size(box) || within * 2 >= Size(area);
    }

    private static long Size(Rectangle box) => (long)box.Width * box.Height;
}
