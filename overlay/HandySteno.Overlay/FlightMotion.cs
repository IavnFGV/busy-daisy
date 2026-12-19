namespace HandySteno.Overlay;

internal readonly record struct FlightBox(double X, double Y, double Width, double Height);
internal readonly record struct FlightFrame(FlightBox Window, FlightBox Sign, double WindowOpacity);

internal static class FlightMotion
{
    public static FlightFrame At(FlightBox row, FlightBox window, FlightBox target, double progress, FlightBox? sourceSign = null)
    {
        var t = Math.Clamp(progress, 0, 1);
        var eased = t * t * (3 - 2 * t);
        var sign = Between(sourceSign ?? row, target, eased);
        sign = sign with { Y = sign.Y - 32 * Math.Sin(Math.PI * eased) };
        return new(Between(row, window, eased), sign, Math.Min(1, t * 4));
    }

    public static FlightBox IconIn(FlightBox button)
    {
        var size = Math.Min(button.Width, button.Height);
        return new(button.X, button.Y + (button.Height - size) / 2, size, size);
    }

    public static double MenuMorph(double progress) => Math.Clamp(progress * 2, 0, 1);

    internal static FlightBox Between(FlightBox a, FlightBox b, double t) => new(
        Mix(a.X, b.X, t), Mix(a.Y, b.Y, t), Mix(a.Width, b.Width, t), Mix(a.Height, b.Height, t));

    internal static double Mix(double a, double b, double t) => a + (b - a) * t;
}
