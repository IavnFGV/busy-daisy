namespace HandySteno.Overlay;

internal static class BarMotionSize
{
    // Windows can leave an intermediate frame's size after removing the animation (#118).
    internal static (double Width, double Height) Choose(
        (double Width, double Height)? target, (double Width, double Height) current) => target ?? current;
}
