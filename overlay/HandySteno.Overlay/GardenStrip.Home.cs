using HandySteno.Motion;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    private Func<Point?>? home;
    internal Func<Point?>? Home
    {
        get => home;
        set { home = value; ClipToBounds = value == null; }
    }
    internal event Action? LeftHome, CameHome;
    internal event Action<GardenHomeFrame>? HomeChanged;
    private GardenHomeFrame homeFrame;
    private bool sweepSpeakers = true;
    private double SweepDuration => 1.6 + HomeDeparture + (Home != null ? .3 + HomeReturn : 0);
    private bool Sweeping(double now) => now - toggleAt < SweepDuration;
    private double HomeDeparture => Home != null ? (MotionTimings.Seconds("fold") + MotionTimings.Seconds("flight")) : 0;
    private double HomeReturn => Home != null ? (MotionTimings.Seconds("flight") + MotionTimings.Seconds("fold")) : 0;
    private double SweepAge(double now) => now - toggleAt - HomeDeparture;
    private void UpdateHome()
    {
        if (Home == null) return;
        var next = GardenHomeMotion.At(HomeFrame);
        bool wasAway = homeFrame.Away;
        homeFrame = next;
        if (!wasAway && next.Away) LeftHome?.Invoke();
        if (wasAway && !next.Away) CameHome?.Invoke();
        HomeChanged?.Invoke(next);
    }

    private void DrawHomeFlight(DrawingContext dc, Point from, Point to, double progress, double lift)
    {
        double p = Ease(progress);
        var center = new Point(Mix(from.X, to.X, p), Mix(from.Y, to.Y, p) - lift * Math.Sin(Math.PI * p));
        DrawHomeRing(dc, center, Accent);
    }

    internal static void DrawHomeRing(DrawingContext dc, Point center, Brush brush)
    {
        foreach (var ray in RaySignShape.Ring(RaySignShape.LogoBars))
        {
            var middle = center + new Vector(ray.X * 8, ray.Y * 8);
            var extent = new Vector(Math.Cos(ray.Angle), Math.Sin(ray.Angle)) * (ray.Half * 8);
            Line(dc, brush, ray.Width * 8, middle - extent, middle + extent);
        }
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        new Rect(RenderSize).Contains(hitTestParameters.HitPoint) ? base.HitTestCore(hitTestParameters) : null;
}
