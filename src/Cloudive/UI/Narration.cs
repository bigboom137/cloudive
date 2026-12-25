using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace Cloudive.UI;

internal static class Narration
{
    /// <summary>
    /// Has a screen reader say something that shows up by itself, if one is running. WPF doesn't do that on its own,
    /// not even for what is marked as a live setting.
    /// </summary>
    public static void Announce(this UIElement element, string text)
    {
        if (text.Length > 0 && AutomationPeer.ListenerExists(AutomationEvents.Notification))
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, text, "Cloudive");
    }
}
