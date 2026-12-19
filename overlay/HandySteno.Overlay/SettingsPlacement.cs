using System.Drawing;

namespace HandySteno.Overlay;

internal static class SettingsPlacement
{
    public static Rectangle Beside(Rectangle owner, Rectangle workArea, Size size, int gap, bool preferLeft = false)
    {
        var width = Math.Min(size.Width, workArea.Width);
        var height = Math.Min(size.Height, workArea.Height);
        var right = owner.Right + gap;
        var left = owner.Left - gap - width;
        var x = preferLeft && left >= workArea.Left ? left : right + width <= workArea.Right ? right : left >= workArea.Left ? left :
            workArea.Right - owner.Right >= owner.Left - workArea.Left ? right : left;
        return new Rectangle(Math.Clamp(x, workArea.Left, workArea.Right - width),
            Math.Clamp(owner.Top, workArea.Top, workArea.Bottom - height), width, height);
    }
}
