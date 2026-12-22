using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// The sign of «Кто говорит»: two people hand a daisy over while the pointer is on the button. While the voices are being
/// told apart they are the daisy of progress: its petals light up one by one, the tail goes round with the work.
/// </summary>
internal sealed class WhoGlyph : FrameworkElement
{
    private static readonly double FoldSeconds = HandySteno.Motion.MotionTimings.Seconds("who-fold");
    private const double Figure = 16, Ring = 10.5;
    public static readonly DependencyProperty AccentProperty = Ink(nameof(Accent)), OthersProperty = Ink(nameof(Others)), RestProperty = Ink(nameof(Rest));
    private static DependencyProperty Ink(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(WhoGlyph),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    // Which ray of the figure becomes which ray of the ring: sorted by the angle from the tail, so none crosses the picture.
    private static readonly int[] Order = Pair();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly RayTicker ticker;
    private double last, dance, fold, shown;
    private bool hovered;
    private double? progress;

    public WhoGlyph()
    {
        SetResourceReference(AccentProperty, "Accent");
        SetResourceReference(OthersProperty, "SoundOthers");
        SetResourceReference(RestProperty, "Line");
        IsHitTestVisible = false;
        ticker = new RayTicker(() => { last = clock.Elapsed.TotalSeconds; CompositionTarget.Rendering += Tick; }, () => CompositionTarget.Rendering -= Tick);
        Loaded += (_, _) => Attach();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Still(); };
        Unloaded += (_, _) => Still();
    }

    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public Brush Others { get => (Brush)GetValue(OthersProperty); set => SetValue(OthersProperty, value); }
    public Brush Rest { get => (Brush)GetValue(RestProperty); set => SetValue(RestProperty, value); }

    /// <summary>The part of the voices that is done, null when nobody works.</summary>
    internal double? Progress
    {
        get => progress;
        set
        {
            if (progress == value) return;
            if (progress == null) shown = value ?? 0;
            progress = value;
            if (!IsVisible || !Moves) Still();
            else Wake();
            InvalidateVisual();
        }
    }

    internal void ShowForShot(double danceAt) { dance = danceAt; InvalidateVisual(); }

    private static bool Moves => RayMotion.Current.Allows(RayRole.Morph);
    private Button? owner;

    private void Attach()
    {
        if (owner != null) return;
        for (var parent = VisualTreeHelper.GetParent(this); parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Button button) { owner = button; break; }
        if (owner == null) return;
        void Look() { hovered = owner.IsMouseOver || owner.IsKeyboardFocused; if (hovered) Wake(); }
        owner.MouseEnter += (_, _) => Look();
        owner.MouseLeave += (_, _) => Look();
        owner.IsKeyboardFocusedChanged += (_, _) => Look();
    }

    private void Wake() { if (IsVisible && Moves) ticker.Want(true); }

    private void Still()
    {
        ticker.Want(false);
        (dance, fold, shown) = (0, progress == null ? 0 : 1, progress ?? shown);
        InvalidateVisual();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (!Moves) { Still(); return; }
        var now = clock.Elapsed.TotalSeconds;
        var step = Math.Min(now - last, .05);
        last = now;
        var working = progress != null;
        fold = Math.Clamp(fold + (working ? step : -step) / FoldSeconds, 0, 1);
        if (progress is { } goal) shown = Math.Abs(goal - shown) < .001 ? goal : shown + (goal - shown) * Math.Min(1, step * 5);
        // The pointer has gone: the daisy still comes back to the hand it started from.
        if (hovered && !working) dance += step;
        else if (dance > 0)
        {
            var turn = Math.Floor(dance / DanceShape.Seconds);
            dance += step;
            if (working || Math.Floor(dance / DanceShape.Seconds) > turn) dance = 0;
        }
        InvalidateVisual();
        if (!(hovered && !working) && dance == 0 && fold == (working ? 1 : 0) && (!working || shown == progress)) ticker.Want(false);
    }

    protected override Size MeasureOverride(Size available) => new(44, 44);

    protected override void OnRender(DrawingContext context)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        if (fold >= 1) { DrawShare(context, center, Ring, shown, i => Between(Accent, Others, i / 24.0), Accent, Rest); return; }
        var figure = DanceShape.Frame(dance);
        var p = RaySignShape.Smooth(fold);
        var ring = p > 0 ? RaySignShape.Ring(RaySignShape.LogoBars) : null;
        for (var i = 0; i < figure.Length; i++)
        {
            var ray = figure[i];
            var ink = Between(Accent, Others, (Math.Clamp(ray.X, -1, 1) + 1) / 2);
            var stroke = Scaled(ray, Figure);
            if (ring != null)
            {
                stroke = RaySignShape.Blend(stroke, Scaled(ring[Order[i]], Ring), p);
                ink = Between(ink, Order[i] == RaySignShape.LogoBars || Order[i] < shown * RaySignShape.LogoBars ? Accent : Rest, p);
            }
            Draw(context, center, stroke, ink);
        }
    }

    /// <summary>A daisy with its share of petals lit; the tail stands where the lit ones end.</summary>
    internal static void DrawShare(DrawingContext context, Point center, double radius, double share, Func<int, Brush> lit, Brush tail, Brush rest)
    {
        const int count = RaySignShape.LogoBars;
        share = Math.Clamp(share, 0, 1);
        var ring = RaySignShape.Ring(count);
        for (var i = 0; i < count; i++)
        {
            Draw(context, center, Scaled(ring[i], radius), i + 1 <= share * count ? lit(i) : rest);
            var part = share * count - i;
            if (part is > 0 and < 1) Draw(context, center, Scaled(ring[i] with { Half = ring[i].Half * part }, radius), lit(i));
        }
        context.PushTransform(new RotateTransform(share * 360, center.X, center.Y));
        Draw(context, center, Scaled(ring[count], radius), tail);
        context.Pop();
    }

    private static RayStroke Scaled(RayStroke ray, double by) =>
        ray with { X = ray.X * by, Y = ray.Y * by, Half = ray.Half * by, Width = ray.Width * by };

    private static void Draw(DrawingContext context, Point center, RayStroke ray, Brush ink)
    {
        var middle = center + new Vector(ray.X, ray.Y);
        var reach = new Vector(Math.Cos(ray.Angle), Math.Sin(ray.Angle)) * ray.Half;
        var pen = new Pen(ink, ray.Width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pen.CanFreeze) pen.Freeze();
        context.DrawLine(pen, middle - reach, middle + reach);
    }

    private static Brush Between(Brush from, Brush to, double p)
    {
        if (from is not SolidColorBrush { Color: var a } || to is not SolidColorBrush { Color: var b }) return p < .5 ? from : to;
        byte Mix(byte x, byte y) => (byte)Math.Round(x + (y - x) * p);
        var brush = new SolidColorBrush(Color.FromRgb(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B)));
        brush.Freeze();
        return brush;
    }

    private static int[] Pair()
    {
        var figure = DanceShape.Frame(0);
        const int count = RaySignShape.LogoBars;
        var order = new int[figure.Length];
        double FromTail(RayStroke ray) => ((Math.Atan2(ray.X, -ray.Y) - RaySignShape.TailAngle) % Math.Tau + Math.Tau) % Math.Tau;
        var sorted = Enumerable.Range(0, figure.Length - 1).OrderBy(i => FromTail(figure[i])).ToArray();
        for (var i = 0; i < sorted.Length; i++) order[sorted[i]] = i * count / sorted.Length;
        order[^1] = count;
        return order;
    }
}

/// <summary>A person in the list: a daisy with the share of their speech in their color.</summary>
internal sealed class ShareDaisy : FrameworkElement
{
    private readonly Brush ink, rest;
    private double share;
    public ShareDaisy(Brush ink, Brush rest) => (this.ink, this.rest) = (ink, rest);
    internal double Share { get => share; set { if (share == value) return; share = value; InvalidateVisual(); } }
    protected override void OnRender(DrawingContext context)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2 / RaySignShape.Reach;
        if (radius > 0) WhoGlyph.DrawShare(context, new(ActualWidth / 2, ActualHeight / 2), radius, share, _ => ink, ink, rest);
    }
}
