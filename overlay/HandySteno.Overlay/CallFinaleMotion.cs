namespace HandySteno.Overlay;

internal static class CallFinaleMotion
{
    internal static double Ease(double progress)
    {
        var t = Math.Clamp(progress, 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static FlightBox Gather(FlightBox source, FlightBox target, double progress) =>
        FlightMotion.Between(source, target, Ease(progress));

    internal static double RayProgress(double progress, int index, int count)
    {
        var delay = index == count ? 0 : .18 * (index + 1) / count;
        return Math.Clamp((progress - delay) / (1 - delay), 0, 1);
    }

    internal static FlightBox RayBox(FlightBox row, FlightBox window, FlightBox target,
        double progress, int index, int count) =>
        FlightMotion.At(row, window, target, 1 - RayProgress(progress, index, count)).Sign;

    internal static double Fade(double progress) => 1 - Ease(progress);
}
