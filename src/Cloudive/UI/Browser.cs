using System.ComponentModel;
using System.Diagnostics;

namespace Cloudive.UI;

internal static class Browser
{
    /// <summary>Opens a web page in the person's own browser. Anything else, such as a file or a program, is left alone.</summary>
    public static bool Open(Uri page)
    {
        if (page.Scheme is not ("http" or "https")) return false;
        try
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            return true;
        }
        // There may be no browser set up to open it.
        catch (Win32Exception) { return false; }
    }
}
