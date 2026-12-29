using Cloudive.Native;

namespace Cloudive.UI;

internal static class Browser
{
    /// <summary>Opens a web page in the person's own browser. Anything else, such as a file or a program, is left alone.</summary>
    public static bool Open(Uri page)
    {
        if (page.Scheme is not ("http" or "https") || !Programs.Has("xdg-open")) return false;
        _ = Programs.LaunchAsync("xdg-open", page.AbsoluteUri);
        return true;
    }
}
