using System.Windows;
using System.Windows.Automation.Peers;

namespace HandySteno.Overlay;

/// <summary>
/// LiveSetting alone is silent in WPF: the peer must raise the event.
/// The screen reader hears a text only when the news about it really changed.
/// </summary>
internal static class Announce
{
    internal static void Changed(FrameworkElement element, string news, ref string? told)
    {
        if (!AnnounceText.Fresh(news, told)) return;
        told = news;
        if (news.Length == 0) return; // Nothing to say, but silence is remembered too.
        (UIElementAutomationPeer.FromElement(element) ?? UIElementAutomationPeer.CreatePeerForElement(element))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
