using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// The sign of the play button: six rays as a fan for «Слушать» turn into two bars of three for «Пауза» in 0.35 s
/// (fan, pause and glyphAt from design/recording-window.html). Without animation it shows the end at once.
/// </summary>
internal sealed class PlayGlyph : FrameworkElement
{
    private static readonly double Seconds = MotionTimings.Seconds("glyph");
    private static readonly RayStroke[] Fan = Enumerable.Range(0, 6)
        .Select(i => new RayStroke(13.5 + 3.45 * i, 22, Math.PI / 2, 10.5 - 1.85 * i, 2.45)).ToArray();
    private static readonly RayStroke[] Bars = Enumerable.Range(0, 6)
        .Select(i => new RayStroke((i < 3 ? 15 : 29) + (i % 3 - 1) * 1.48, 22, Math.PI / 2, 9, 1.7)).ToArray();
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(PlayGlyph),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private double shown, wanted;
    private GardenHomeFrame home;
    private bool away, claimed, alreadyFolded;

    private double? share;
    /// <summary>The part of the loudness that is counted: shown in the button while the tractor is out.</summary>
    internal double? Share { get => share; set { if (share == value) return; share = value; InvalidateVisual(); } }

    internal void LeaveHome() { away = true; InvalidateVisual(); }
    internal void ArriveHome() { away = false; InvalidateVisual(); }
    internal void ClaimButton() { claimed = true; shown = wanted; InvalidateVisual(); }
    internal void ResetHome() { claimed = alreadyFolded = away = false; home = default; InvalidateVisual(); }

    internal void ShowHome(GardenHomeFrame frame)
    {
        var before = (home, claimed, alreadyFolded);
        if (frame.Place == GardenHomePlace.Leaving && home.Place == GardenHomePlace.Home)
        {
            alreadyFolded = home.Fold == 1 && !claimed;
            claimed = false;
        }
        if (frame.Place == GardenHomePlace.Home && frame.Fold == 0) claimed = false;
        home = frame;
        // The breeze over the scale repeats the same frame.
        if (before != (home, claimed, alreadyFolded)) InvalidateVisual();
    }
    private TimeSpan? lastFrame;

    public PlayGlyph()
    {
        SetResourceReference(FillProperty, "Accent");
        Unloaded += (_, _) => StopTicking();
    }

    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    /// <summary>True: the pause bars, the sound is playing.</summary>
    public bool Playing
    {
        get => wanted == 1;
        set
        {
            wanted = value ? 1 : 0;
            if (claimed) { shown = wanted; StopTicking(); InvalidateVisual(); return; }
            if (shown == wanted) return;
            if (!IsLoaded || !RayMotion.Current.Allows(RayRole.Morph))
            {
                shown = wanted;
                InvalidateVisual();
                return;
            }
            if (lastFrame != null) return; // Already on its way: it turns toward the new goal from where it is.
            CompositionTarget.Rendering += Tick;
            lastFrame = TimeSpan.MinValue;
        }
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (lastFrame is { } before && before != TimeSpan.MinValue && now > before)
        {
            var step = Math.Min((now - before).TotalSeconds, 1 / 30.0) / Seconds;
            shown = wanted > shown ? Math.Min(wanted, shown + step) : Math.Max(wanted, shown - step);
        }
        lastFrame = now;
        if (shown == wanted || !RayMotion.Current.Allows(RayRole.Morph)) { shown = wanted; StopTicking(); }
        InvalidateVisual();
    }

    private void StopTicking()
    {
        if (lastFrame == null) return;
        CompositionTarget.Rendering -= Tick;
        lastFrame = null;
    }

    protected override Size MeasureOverride(Size available) => new(44, 44);

    protected override void OnRender(DrawingContext context)
    {
        var gone = away && RayMotion.Current.Allows(RayRole.Morph);
        if (!claimed && share is { } part && (gone || !RayMotion.Current.Allows(RayRole.Morph)))
        {
            var others = (Brush)FindResource("Others");
            WhoGlyph.DrawShare(context, new(ActualWidth / 2, ActualHeight / 2), 10.5, part, i => WhoGlyph.Between(Fill, others, i / 24.0), Fill, (Brush)FindResource("Line"));
            return;
        }
        if (!claimed && gone) return;
        var p = RaySignShape.Smooth(shown);
        var scale = Math.Min(ActualWidth, ActualHeight) / 44;
        double fold = claimed || !RayMotion.Current.Allows(RayRole.Morph) ? 0 : RaySignShape.Smooth(alreadyFolded && home.Place == GardenHomePlace.Leaving ? 1 : home.Fold);
        if (fold > 0)
        {
            DrawFold(context, p, fold, scale);
            return;
        }
        for (var i = 0; i < Fan.Length; i++)
        {
            var (a, b) = (Fan[i], Bars[i]);
            var pen = new Pen(Fill, (a.Width + (b.Width - a.Width) * p) * scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            var x = (a.X + (b.X - a.X) * p) * scale;
            var half = (a.Half + (b.Half - a.Half) * p) * scale;
            var y = a.Y * scale;
            context.DrawLine(pen, new Point(x, y - half), new Point(x, y + half));
        }
    }

    private void DrawFold(DrawingContext dc, double playing, double fold, double scale)
    {
        var ring = RaySignShape.Ring(RaySignShape.LogoBars);
        for (int i = 0; i < ring.Length; i++)
        {
            int group = Math.Min(5, i / 4);
            var (a, b) = (Fan[group], Bars[group]);
            var half = RaySignShape.Mix(a.Half, b.Half, playing);
            var ray = ring[i];
            double x = RaySignShape.Mix(RaySignShape.Mix(a.X, b.X, playing), 22 + ray.X * 8, fold);
            double y = RaySignShape.Mix(22 + half * (-.75 + .5 * (i % 4)), 22 + ray.Y * 8, fold);
            double angle = RaySignShape.Mix(Math.PI / 2, ray.Angle, fold);
            double length = RaySignShape.Mix(half / 4, ray.Half * 8, fold) * scale;
            var center = new Point(x * scale, y * scale);
            var extent = new Vector(Math.Cos(angle), Math.Sin(angle)) * length;
            var pen = new Pen(Fill, RaySignShape.Mix(RaySignShape.Mix(a.Width, b.Width, playing), ray.Width * 8, fold) * scale)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(pen, center - extent, center + extent);
        }
    }
}
