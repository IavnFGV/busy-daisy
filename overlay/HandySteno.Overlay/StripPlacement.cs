using System.Drawing;

namespace HandySteno.Overlay;

internal static class StripPlacement
{
    public static Point AtTop(Rectangle workArea, double width, uint dpi)
    {
        var pixelWidth = (int)Math.Round(width * dpi / 96.0);
        return new Point(workArea.Left + Math.Max(0, (workArea.Width - pixelWidth) / 2), workArea.Top);
    }
}
