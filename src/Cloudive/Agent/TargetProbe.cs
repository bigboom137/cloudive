using System.Windows.Automation;
using Cloudive.Native;

namespace Cloudive.Agent;

/// <summary>Asks Windows UI Automation what is under the cursor or has focus.</summary>
internal static class TargetProbe
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(600);

    public static async Task<ActionTarget> InspectAsync(Px? click)
    {
        var process = Win32.ProcessName(Win32.GetForegroundWindow());
        // Unresponsive apps can hang these calls. A slow answer counts as no answer.
        var lookup = Task.Run(() => ControlName(click));
        var name = await Task.WhenAny(lookup, Task.Delay(Limit)) == lookup ? await lookup : "";
        return new ActionTarget(process, name);
    }

    private static string ControlName(Px? click)
    {
        try
        {
            var element = click is { } p ? AutomationElement.FromPoint(new System.Windows.Point(p.X, p.Y)) : AutomationElement.FocusedElement;
            // The hit is often the text or icon inside a button, so look a little way up for the button itself.
            for (var depth = 0; element is not null && depth < 4; depth++)
            {
                var type = element.Current.ControlType;
                if (type == ControlType.Button || type == ControlType.SplitButton || type == ControlType.Hyperlink || type == ControlType.MenuItem)
                    return element.Current.Name ?? "";
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
        }
        catch (Exception e) when (e is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException or TimeoutException) { }
        return "";
    }
}
