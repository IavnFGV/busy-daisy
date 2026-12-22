using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// The sign of «Текст»: the tube of a stethoscope goes under a sheet and listens to it («Обнимает листок» of
/// design/player-buttons.html). While the words are being recognized its rays are the daisy of progress.
/// </summary>
internal sealed class TextGlyph : FrameworkElement
{
    private const double Figure = 16, Ring = 10.5, Thick = .07;
    private static readonly double FoldSeconds = HandySteno.Motion.MotionTimings.Seconds("who-fold");
    private static readonly RayStroke[] Rays = Shape();
    // The sheet has the color of the text, the tube and the head are the agronomist's.
    private static readonly int Sheet = 7 + 7 + 9 + 8;
    private static readonly (int Ray, int Petal)[] Pairs = Pair();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly RayTicker ticker;
    private double last, fold, shown;
    private double? share;

    public TextGlyph()
    {
        IsHitTestVisible = false;
        ticker = new RayTicker(() => { last = clock.Elapsed.TotalSeconds; CompositionTarget.Rendering += Tick; }, () => CompositionTarget.Rendering -= Tick);
        IsVisibleChanged += (_, _) => Still();
        Unloaded += (_, _) => Still();
    }

    /// <summary>The part of the recording that is text already, null when nobody works.</summary>
    internal double? Share
    {
        get => share;
        set
        {
            if (share == value) return;
            if (share == null) shown = value ?? 0;
            share = value;
            if (IsVisible && RayMotion.Current.Allows(RayRole.Morph)) ticker.Want(true);
            else Still();
            InvalidateVisual();
        }
    }

    private void Still()
    {
        ticker.Want(false);
        (fold, shown) = (share == null ? 0 : 1, share ?? shown);
        InvalidateVisual();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (!RayMotion.Current.Allows(RayRole.Morph)) { Still(); return; }
        var now = clock.Elapsed.TotalSeconds;
        var step = Math.Min(now - last, .05);
        last = now;
        fold = Math.Clamp(fold + (share != null ? step : -step) / FoldSeconds, 0, 1);
        if (share is { } goal) shown = Math.Abs(goal - shown) < .001 ? goal : shown + (goal - shown) * Math.Min(1, step * 5);
        InvalidateVisual();
        if (fold == (share == null ? 0 : 1) && (share == null || shown == share)) ticker.Want(false);
    }

    protected override Size MeasureOverride(Size available) => new(44, 44);

    protected override void OnRender(DrawingContext context)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        Brush accent = (Brush)FindResource("Accent"), others = (Brush)FindResource("SoundOthers"), rest = (Brush)FindResource("Line");
        if (fold >= 1) { WhoGlyph.DrawShare(context, center, Ring, shown, i => WhoGlyph.Between(accent, others, i / 24.0), accent, rest); return; }
        Brush Own(int ray) => ray >= Sheet && ray < Rays.Length - 1 ? others : accent;
        var p = RaySignShape.Smooth(fold);
        if (p <= 0)
        {
            for (var i = 0; i < Rays.Length; i++) WhoGlyph.Draw(context, center, WhoGlyph.Scaled(Rays[i], Figure), Own(i));
            return;
        }
        var ring = RaySignShape.Ring(RaySignShape.LogoBars);
        foreach (var (ray, petal) in Pairs)
            WhoGlyph.Draw(context, center, RaySignShape.Blend(WhoGlyph.Scaled(Rays[ray], Figure), WhoGlyph.Scaled(ring[petal], Ring), p),
                WhoGlyph.Between(Own(ray), petal == RaySignShape.LogoBars || petal < shown * RaySignShape.LogoBars ? accent : rest, p));
    }

    private static RayStroke[] Shape()
    {
        var rays = new List<RayStroke>();
        foreach (var d in new[] { -1, 1 })
            DanceShape.Cut(7, Thick, rays, Smooth((-.62 + d * .1984, -.95), (-.62 + d * .304, -.8291), (-.62 + d * .32, -.5594), (-.62 + d * .2112, -.2525), (-.62 + d * .0256, -.02)));
        DanceShape.Cut(9, Thick, rays, Smooth((-.62, .38), (-.56, .68), (-.3, .88), (.1, .92), (.46, .86)));
        DanceShape.Cut(8, Thick, rays, [.. Enumerable.Range(0, 41).Select(i => new DanceShape.Point(.66 + .2 * Math.Cos(Math.Tau * i / 40), .72 + .2 * Math.Sin(Math.Tau * i / 40)))]);
        DanceShape.Cut(25, Thick, rays, new(-.02, .42), new(-.02, -.9), new(.582, -.9), new(.84, -.642), new(.84, .42), new(-.02, .42));
        DanceShape.Cut(3, .08, rays, new(.169, -.501), new(.651, -.501));
        DanceShape.Cut(3, .08, rays, new(.169, -.189), new(.651, -.189));
        DanceShape.Cut(2, .08, rays, new(.169, .123), new(.453, .123));
        rays.Add(new(-.62, .17, Math.PI / 2, .15, Thick));
        return [.. rays];
    }

    // A smooth line through the points (Catmull-Rom).
    private static DanceShape.Point[] Smooth(params (double X, double Y)[] p)
    {
        var line = new List<DanceShape.Point>();
        for (var i = 0; i < p.Length - 1; i++)
        {
            var (a, b, c, d) = (p[Math.Max(0, i - 1)], p[i], p[i + 1], p[Math.Min(p.Length - 1, i + 2)]);
            for (var j = 0; j < 8; j++)
            {
                var t = j / 8.0;
                double At(double a, double b, double c, double d) =>
                    .5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t);
                line.Add(new(At(a.X, b.X, c.X, d.X), At(a.Y, b.Y, c.Y, d.Y)));
            }
        }
        line.Add(new(p[^1].X, p[^1].Y));
        return [.. line];
    }

    private static (int, int)[] Pair()
    {
        const int count = RaySignShape.LogoBars;
        double FromTail(RayStroke ray) => ((Math.Atan2(ray.X, -ray.Y) - RaySignShape.TailAngle) % Math.Tau + Math.Tau) % Math.Tau;
        var sorted = Enumerable.Range(0, Rays.Length - 1).OrderBy(i => FromTail(Rays[i])).ToArray();
        return [.. sorted.Select((ray, i) => (ray, i * count / sorted.Length)), (Rays.Length - 1, count)];
    }
}
