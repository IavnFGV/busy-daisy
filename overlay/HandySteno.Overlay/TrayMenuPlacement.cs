using System.Drawing;

namespace HandySteno.Overlay;

internal static class TrayMenuPlacement
{
    /// <summary>
    /// Over the icon near the clock, its right edge in line with the icon. The taskbar may stand on any side,
    /// so the menu goes to whichever side of the icon has room, and never leaves the work area.
    /// </summary>
    public static Rectangle Beside(Rectangle icon, Rectangle workArea, Size size, int gap)
    {
        var width = Math.Min(size.Width, workArea.Width);
        var height = Math.Min(size.Height, workArea.Height);
        int x, y;
        if (icon.Top >= workArea.Bottom - 1) (x, y) = (icon.Right - width, workArea.Bottom - gap - height); // Taskbar below.
        else if (icon.Bottom <= workArea.Top + 1) (x, y) = (icon.Right - width, workArea.Top + gap); // Above.
        else if (icon.Left >= workArea.Right - 1) (x, y) = (workArea.Right - gap - width, icon.Bottom - height); // Right.
        else if (icon.Right <= workArea.Left + 1) (x, y) = (workArea.Left + gap, icon.Bottom - height); // Left.
        else (x, y) = (icon.Right - width, icon.Top - gap - height); // The icon is in the overflow flyout.
        return new Rectangle(Math.Clamp(x, workArea.Left, workArea.Right - width),
            Math.Clamp(y, workArea.Top, workArea.Bottom - height), width, height);
    }
}
