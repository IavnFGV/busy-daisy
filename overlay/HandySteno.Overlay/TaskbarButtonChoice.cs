using System.Drawing;

namespace HandySteno.Overlay;

internal static class TaskbarButtonChoice
{
    /// <summary>The program's own taskbar button when it looks sane, otherwise the square around the cursor.</summary>
    public static Rectangle? Pick(Rectangle? button, Rectangle screen, Rectangle? cursor)
    {
        if (button is { Width: > 0, Height: > 0 } found && screen.Contains(found) && found.Width <= 600 && found.Height <= 200)
            return found;
        return cursor;
    }
}
