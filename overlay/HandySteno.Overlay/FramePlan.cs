using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Pure choices for the player's frame previews.</summary>
internal static class FramePlan
{
    /// <summary>The frame nearest in time; a tie takes the earlier frame.</summary>
    public static RecordingFrame? Nearest(IReadOnlyList<RecordingFrame>? frames, double time)
    {
        if (frames is not { Count: > 0 }) return null;
        var best = frames[0];
        var distance = Math.Abs(best.AtS - time);
        for (var i = 1; i < frames.Count; i++)
        {
            var frame = frames[i];
            var next = Math.Abs(frame.AtS - time);
            if (next < distance || next == distance && frame.AtS < best.AtS)
            {
                best = frame;
                distance = next;
            }
        }
        return best;
    }

    /// <summary>Left of a card centered on the anchor and kept between the edges.</summary>
    public static double CardLeft(double anchorX, double width, double left, double right) =>
        Math.Clamp(anchorX - width / 2, left, Math.Max(left, right - width));

    /// <summary>Top of a card above the anchor, clearing the loupe if asked, kept between the edges.</summary>
    public static double CardTop(double anchorY, double height, double top, double bottom, double gap = 10, double? clearAbove = null)
    {
        var edge = anchorY - gap;
        if (clearAbove is { } clear) edge = Math.Min(edge, clear - gap);
        return Math.Clamp(edge - height, top, Math.Max(top, bottom - height));
    }

    /// <summary>The whole picture inside the box, not stretched: a video may be upright.</summary>
    public static (double X, double Y, double Width, double Height) Fit(double width, double height, double boxWidth, double boxHeight)
    {
        if (width <= 0 || height <= 0) return (0, 0, boxWidth, boxHeight);
        var scale = Math.Min(boxWidth / width, boxHeight / height);
        return ((boxWidth - width * scale) / 2, (boxHeight - height * scale) / 2, width * scale, height * scale);
    }
}
