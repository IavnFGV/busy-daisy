namespace HandySteno.Overlay;

public sealed class ScaleZoom(double duration, double center, double window = 60, double strengthMix = 1)
{
    public const double DefaultWindow = 60;
    public double Duration { get; } = Math.Max(0, duration);
    public double Center { get; } = Math.Clamp(center, 0, Math.Max(0, duration));
    public double Window { get; } = ClampWindow(window);
    public double Start => Center - Window / 2;
    public double End => Center + Window / 2;
    // At least 3 and 1.6 so a short recording still visibly zooms.
    public double Strength => Math.Clamp(Duration / Window / 4, 3, 12) * Math.Clamp(strengthMix, 0, 1);
    public double LoupeSize => Math.Clamp(1.6 + Math.Log2(Math.Max(1, Duration / Window)) / 6, 1.6, 2.2);
    public static double ClampWindow(double seconds) => Math.Clamp(seconds, 10, 600);
    public static double Wheel(double seconds, int delta) => ClampWindow(seconds * Math.Pow(.8, delta / 120.0));

    private double Focus => Duration > 0 ? Center / Duration : 0;
    private double Radius(double fraction) => Math.Min(.18, fraction == Focus ? Math.Max(Focus, 1 - Focus) : fraction < Focus ? Focus : 1 - Focus);

    public double Warp(double time)
    {
        if (Duration == 0) return 0;
        double u = Math.Clamp(time / Duration, 0, 1);
        double r = Radius(u), d = u - Focus;
        if (r == 0 || Math.Abs(d) >= r) return u;
        double q = Math.Abs(d) / r;
        return Focus + d * (Strength + 1) / (1 + Strength * q);
    }

    public double Unwarp(double fraction)
    {
        double u = Math.Clamp(fraction, 0, 1), r = Radius(u), d = u - Focus;
        if (r == 0 || Math.Abs(d) >= r) return u * Duration;
        return (Focus + d / (1 + Strength - Strength * Math.Abs(d) / r)) * Duration;
    }

    public double Stretch(double time)
    {
        if (Duration == 0) return 1;
        double u = Math.Clamp(time / Duration, 0, 1), r = Radius(u);
        double q = r > 0 ? Math.Abs(u - Focus) / r : 1;
        return q >= 1 ? 1 : (Strength + 1) / Math.Pow(1 + Strength * q, 2);
    }

    public double SignSize(double time) => Math.Clamp(1 + .45 * Math.Log2(Stretch(time)), 1, 2.6);
    public double LoupeFraction(double time) => (time - Start) / Window;
    public double LoupeTime(double fraction) => Math.Clamp(Start + Math.Clamp(fraction, 0, 1) * Window, 0, Duration);
}
