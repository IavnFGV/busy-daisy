using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// The sign of «Кто говорит»: two people hand a daisy over while the pointer is on the button. While the voices are being
/// told apart the left one, the gardener, is away on the scale, and his friend thinks and becomes the daisy of progress:
/// its petals light up one by one, the tail goes round with the work.
/// </summary>
internal sealed class WhoGlyph : FrameworkElement
{
    private static readonly double FoldSeconds = HandySteno.Motion.MotionTimings.Seconds("who-fold");
    private const double Figure = 16, Ring = 10.5;
    public static readonly DependencyProperty AccentProperty = Ink(nameof(Accent)), OthersProperty = Ink(nameof(Others)), RestProperty = Ink(nameof(Rest));
    private static DependencyProperty Ink(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(WhoGlyph),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    // Which ray of the figure becomes which ray of the ring: sorted by the angle from the tail, so none crosses the picture.
    private static readonly (int Ray, int Petal)[] Both = Pair(_ => true, 0), Friend = Pair(DanceShape.Friend, 0), Gardener = Pair(i => !DanceShape.Friend(i), Side);
    private const double Side = -.64, Daisy = 8;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly RayTicker ticker;
    private double last, dance, fold, shown, think;
    private bool hovered, apart;
    private GardenHomeFrame home;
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

    /// <summary>Where the gardener stands: from here he flies to the scale.</summary>
    internal Point GardenerPlace => new(ActualWidth / 2 + Side * Figure, ActualHeight / 2);

    internal void ResetHome() { home = default; apart = false; think = 0; if (progress == null) fold = 0; InvalidateVisual(); }

    internal void ShowHome(GardenHomeFrame frame)
    {
        if (frame == home) return;
        var leaves = home.Place == GardenHomePlace.Home && frame.Place != GardenHomePlace.Home;
        home = frame;
        // Already one daisy of both: he goes out of it, there is nobody to fold.
        if (leaves) apart = fold == 0;
        else if (frame.Place == GardenHomePlace.Home) apart = false;
        InvalidateVisual();
        Wake();
    }

    internal void ShowForShot(double danceAt) { dance = danceAt; InvalidateVisual(); }

    private static bool Moves => RayMotion.Current.Allows(RayRole.Morph);
    private Button? owner;

    private void Attach() => owner ??= WatchButton(this, on => { hovered = on; if (on) Wake(); });

    /// <summary>Tells when the pointer or the keyboard comes to the button a sign lives in. Null: it lives in no button.</summary>
    internal static Button? WatchButton(FrameworkElement sign, Action<bool> look)
    {
        for (var parent = VisualTreeHelper.GetParent(sign); parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Button button)
            {
                void Look() => look(button.IsMouseOver || button.IsKeyboardFocused);
                button.MouseEnter += (_, _) => Look();
                button.MouseLeave += (_, _) => Look();
                button.IsKeyboardFocusedChanged += (_, _) => Look();
                return button;
            }
        return null;
    }

    private void Wake() { if (IsVisible && Moves) ticker.Want(true); }

    private void Still()
    {
        ticker.Want(false);
        think = home.Place == GardenHomePlace.Home ? 0 : 1;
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
        var together = home.Place == GardenHomePlace.Home;
        // He thinks while his friend is leaving, then he is the progress.
        var folds = working && home.Place != GardenHomePlace.Leaving;
        fold = Math.Clamp(fold + (folds || working && fold > 0 ? step : -step) / FoldSeconds, 0, 1);
        if (fold == 1 && !together) apart = true;
        think = Math.Clamp(think + (together ? -step : step) / FoldSeconds, 0, 1);
        if (progress is { } goal) shown = Math.Abs(goal - shown) < .001 ? goal : shown + (goal - shown) * Math.Min(1, step * 5);
        // The pointer has gone: the daisy still comes back to the hand it started from.
        if (hovered && !working && together) dance += step;
        else if (dance > 0)
        {
            var turn = Math.Floor(dance / DanceShape.Seconds);
            dance += step;
            // Leaving in the middle of the dance they fold from where they are.
            if (working || !together) dance = fold == 1 || think == 1 ? 0 : dance - step;
            else if (Math.Floor(dance / DanceShape.Seconds) > turn) dance = 0;
        }
        InvalidateVisual();
        if (!(hovered && !working && together) && dance == 0 && fold == (folds ? 1 : 0) && think == (together ? 0 : 1) && (!working || shown == progress)) ticker.Want(false);
    }

    protected override Size MeasureOverride(Size available) => new(44, 44);

    protected override void OnRender(DrawingContext context)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var figure = DanceShape.Frame(dance);
        if (think > 0)
        {
            var pose = DanceShape.Frame(0, true);
            for (var i = 0; i < figure.Length; i++) figure[i] = RaySignShape.Blend(figure[i], pose[i], RaySignShape.Smooth(think));
        }
        var alone = apart || fold == 0 && home.Place != GardenHomePlace.Home;
        if (fold >= 1) DrawShare(context, center, Ring, shown, i => Between(Accent, Others, i / 24.0), Accent, Rest);
        else
            Fold(context, center, figure, alone ? Friend : Both, alone ? DanceShape.Friend : _ => true, RaySignShape.Smooth(fold), center, Ring,
                petal => petal == RaySignShape.LogoBars || petal < shown * RaySignShape.LogoBars ? Accent : Rest);
        // The gardener folds into the daisy that flies; back home beside a daisy of progress he is a part of it.
        if (alone && !home.Away && (progress == null || home.Place == GardenHomePlace.Leaving))
            Fold(context, center, figure, Gardener, i => !DanceShape.Friend(i), RaySignShape.Smooth(home.Fold), GardenerPlace, Daisy, _ => Accent);
    }

    private void Fold(DrawingContext context, Point center, RayStroke[] figure, (int Ray, int Petal)[] pairs, Func<int, bool> own, double p,
        Point ringCenter, double radius, Func<int, Brush> color)
    {
        Brush Own(RayStroke ray) => Between(Accent, Others, (Math.Clamp(ray.X, -1, 1) + 1) / 2);
        if (p <= 0)
        {
            for (var i = 0; i < figure.Length; i++)
                if (own(i)) Draw(context, center, Scaled(figure[i], Figure), Own(figure[i]));
            return;
        }
        var ring = RaySignShape.Ring(RaySignShape.LogoBars);
        var shift = ringCenter - center;
        foreach (var (i, petal) in pairs)
        {
            var to = Scaled(ring[petal], radius);
            to = to with { X = to.X + shift.X, Y = to.Y + shift.Y };
            Draw(context, center, RaySignShape.Blend(Scaled(figure[i], Figure), to, p), Between(Own(figure[i]), color(petal), p));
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

    internal static RayStroke Scaled(RayStroke ray, double by) =>
        ray with { X = ray.X * by, Y = ray.Y * by, Half = ray.Half * by, Width = ray.Width * by };

    internal static void Draw(DrawingContext context, Point center, RayStroke ray, Brush ink)
    {
        var middle = center + new Vector(ray.X, ray.Y);
        var reach = new Vector(Math.Cos(ray.Angle), Math.Sin(ray.Angle)) * ray.Half;
        var pen = new Pen(ink, ray.Width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pen.CanFreeze) pen.Freeze();
        context.DrawLine(pen, middle - reach, middle + reach);
    }

    internal static Brush Between(Brush from, Brush to, double p)
    {
        if (from is not SolidColorBrush { Color: var a } || to is not SolidColorBrush { Color: var b }) return p < .5 ? from : to;
        // The line color is see-through: each color counts by its own opacity, or the middle would be black.
        double alpha = a.A + (b.A - a.A) * p;
        byte Mix(byte x, byte y) => alpha <= 0 ? (byte)0 : (byte)Math.Round((x * a.A * (1 - p) + y * b.A * p) / alpha);
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha), Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B)));
        brush.Freeze();
        return brush;
    }

    // Every petal gets a ray and every ray a petal, whichever there are more of.
    private static (int, int)[] Pair(Func<int, bool> own, double x)
    {
        var figure = DanceShape.Frame(0);
        const int count = RaySignShape.LogoBars;
        var handle = figure.Length - 1;
        double FromTail(RayStroke ray) => ((Math.Atan2(ray.X - x, -ray.Y) - RaySignShape.TailAngle) % Math.Tau + Math.Tau) % Math.Tau;
        var sorted = Enumerable.Range(0, handle).Where(own).OrderBy(i => FromTail(figure[i])).ToArray();
        var pairs = Math.Max(sorted.Length, count);
        return [.. Enumerable.Range(0, pairs).Select(i => (sorted[i * sorted.Length / pairs], i * count / pairs)), (own(handle) ? handle : sorted[0], count)];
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
