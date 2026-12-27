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
    internal event Action<GardenHomeFrame>? HomeChanged, GardenerHomeChanged;
    /// <summary>The gardener in the button «Кто говорит»; null when there is no such button.</summary>
    internal Func<Point?>? GardenerHome { get; set; }
    private GardenHomeFrame homeFrame, tripFrame;
    // The check box: whoever drives out for it goes from his own button and back to it.
    private bool gardenerTrip;
    private void UpdateHome()
    {
        if (Home == null) return;
        var next = GardenHomeMotion.At(HomeFrame);
        if (tripFrame.Place == GardenHomePlace.Home && next.Place != GardenHomePlace.Home)
            gardenerTrip = scene.Trip && scene.Ribbon.State == "скрыт" && GardenerHome?.Invoke() != null;
        tripFrame = next;
        GardenerHomeChanged?.Invoke(gardenerTrip && next.Place != GardenHomePlace.Home ? next : GardenHomeMotion.Gardener(GardenerFrame));
        if (gardenerTrip) next = default;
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
