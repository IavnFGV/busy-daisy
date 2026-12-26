using System.Windows;
using BusyGarden.Wpf;

namespace HandySteno.Overlay;

/// <summary>A small window that stands beside its owner and moves together with it.</summary>
internal static class BesideWindow
{
    /// <summary>Beside the owner, or over its right edge when there is no room.</summary>
    public static void Open(BusyGardenWindow window, Window owner)
    {
        const double shade = BusyGardenWindow.Shade; // The shadow is inside the window and may lie over the owner.
        window.Owner = owner;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        var area = SystemParameters.WorkArea;
        var place = owner.WindowState == WindowState.Normal ? new Rect(owner.Left, owner.Top, owner.ActualWidth, owner.ActualHeight) : area;
        // The work area is the one of the main screen: on another one the window just stands inside its owner.
        var room = area.Contains(place.TopLeft) && place.Right + 8 + window.Width - 2 * shade <= area.Right;
        window.Left = room ? place.Right + 8 - shade : place.Right - window.Width - 16 + shade;
        window.Top = place.Top + 60 - shade;
        var before = new Point(owner.Left, owner.Top);
        void Follow(object? sender, EventArgs e)
        {
            if (owner.WindowState == WindowState.Normal)
            {
                window.Left += owner.Left - before.X;
                window.Top += owner.Top - before.Y;
            }
            before = new(owner.Left, owner.Top);
        }
        owner.LocationChanged += Follow;
        window.Closed += (_, _) => owner.LocationChanged -= Follow;
        window.Show();
    }
}
