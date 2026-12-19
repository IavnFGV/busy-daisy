namespace HandySteno.Overlay;

internal static class MenuPlacement
{
    internal static double Axis(double anchor, double opposite, double size, double start, double end)
    {
        var position = anchor + size <= end ? anchor : opposite - size;
        return Math.Clamp(position, start, Math.Max(start, end - size));
    }
}
