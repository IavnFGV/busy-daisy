using System.Drawing;

namespace HandySteno.Overlay;

/// <summary>The part of the desktop a flight needs: everything it touches, without the taskbar.</summary>
internal static class FlightLayerBounds
{
    internal static Rectangle Of(IReadOnlyList<Rectangle> boxes,
        IReadOnlyList<(Rectangle Screen, Rectangle Work, double Scale)> monitors, bool liftsSign)
    {
        var bounds = boxes.Aggregate(Rectangle.Union);
        bounds.Inflate(24, 24);
        var touched = monitors.Where(m => m.Screen.IntersectsWith(bounds)).ToArray();
        if (touched.Length == 0) return Rectangle.Empty;
        // The sign takes an upward arc in WPF units, including on high-DPI monitors.
        var lift = liftsSign ? (int)Math.Ceiling(FlightMotion.SignLift * touched.Max(m => m.Scale)) : 0;
        bounds = Rectangle.FromLTRB(bounds.Left, bounds.Top - lift, bounds.Right, bounds.Bottom);
        var clipped = Rectangle.Empty;
        foreach (var monitor in monitors)
        {
            var part = Rectangle.Intersect(bounds, monitor.Work);
            if (part.Width > 0 && part.Height > 0)
                clipped = clipped.IsEmpty ? part : Rectangle.Union(clipped, part);
        }
        return clipped;
    }
}
