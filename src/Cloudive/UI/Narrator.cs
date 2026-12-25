using System.Windows;
using System.Windows.Automation.Peers;

namespace Cloudive.UI;

/// <summary>WPF doesn't tell screen readers when the words in a live region change, so that has to be done here.</summary>
internal static class Narrator
{
    /// <param name="region">Something with a LiveSetting, once it says what it should.</param>
    public static void Announce(UIElement region)
    {
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(region)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
