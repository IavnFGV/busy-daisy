using System.Windows;

namespace HandySteno.Overlay;

/// <summary>
/// The language changes in open windows. {garden:Text} does it by itself, and what is drawn by the state of the call is drawn
/// again by CallClient.ChangeLanguageAsync. This is for texts a window sets once.
/// </summary>
internal static class LanguageFollow
{
    /// <summary>A part that is away draws when it comes back, and is not held in memory.</summary>
    internal static void FollowLanguage(this FrameworkElement part, Action draw)
    {
        var drawn = Speech.Russian;
        void Draw()
        {
            if (drawn == Speech.Russian) return;
            drawn = Speech.Russian;
            ((App)Application.Current).Guard(draw);
        }
        part.Loaded += (_, _) => { BusyGarden.Wpf.Speech.Changed -= Draw; BusyGarden.Wpf.Speech.Changed += Draw; Draw(); };
        part.Unloaded += (_, _) => BusyGarden.Wpf.Speech.Changed -= Draw;
    }
}
