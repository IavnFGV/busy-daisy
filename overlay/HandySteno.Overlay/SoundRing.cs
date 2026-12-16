using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace HandySteno.Overlay;

public sealed class SoundRing : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(SoundRing),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Dim = 0.38, Floor = 0.03;
    private static readonly Ray[] Large = MakeRays(48), Small = MakeRays(24);
    private readonly double[] history = new double[6];
    private readonly DispatcherTimer timer = new(DispatcherPriority.Render)
        { Interval = TimeSpan.FromSeconds(1.0 / 30) };
    private int head;
    private double target;
    private long sampledAt, tickedAt, turnedAt;
    private bool muted;

    private readonly record struct Ray(Vector Direction, double Crest);

    public SoundRing()
    {
        timer.Tick += Tick;
        IsVisibleChanged += (_, _) => Refresh();
        Loaded += (_, _) => SystemParameters.StaticPropertyChanged += MotionChanged;
        Unloaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= MotionChanged;
            timer.Stop();
        };
    }

    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    /// <summary>The line that crosses the microphone out.</summary>
    public static readonly DependencyProperty CutProperty = DependencyProperty.Register(
        nameof(Cut), typeof(Brush), typeof(SoundRing),
        new FrameworkPropertyMetadata(Brushes.Red, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Cut { get => (Brush)GetValue(CutProperty); set => SetValue(CutProperty, value); }

    /// <summary>The rays gather into a crossed out microphone and fly back.</summary>
    public bool Muted
    {
        get => muted;
        set
        {
            if (muted == value) return;
            muted = value;
            turnedAt = Stopwatch.GetTimestamp();
            if (!IsVisible) return;
            InvalidateVisual();
            if (!SystemParameters.ClientAreaAnimation || timer.IsEnabled) return;
            tickedAt = turnedAt;
            timer.Start();
        }
    }

    public bool Compact { get; set; }
    public bool Others { get; set; }

    public void Push(double peak)
    {
        var level = SoundState.Loudness(peak);
        target = level > Floor ? level : 0;
        sampledAt = Stopwatch.GetTimestamp();
        if (!IsVisible) return;
        if (!SystemParameters.ClientAreaAnimation)
        {
            if (history[head] != target) Refresh();
        }
        else if (target > 0 && !timer.IsEnabled)
        {
            tickedAt = sampledAt;
            timer.Start();
        }
    }

    public void Clear()
    {
        target = 0;
        Refresh();
    }

    private void MotionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Refresh();
    }

    private void Refresh()
    {
        timer.Stop();
        turnedAt = 0; // A ring that has just appeared shows the result, not the way to it.
        if (!IsVisible) return;
        var level = CurrentTarget();
        Array.Fill(history, level);
        InvalidateVisual();
        if (!SystemParameters.ClientAreaAnimation || level == 0) return;
        tickedAt = Stopwatch.GetTimestamp();
        timer.Start();
    }

    private double Turned() => turnedAt == 0 || !SystemParameters.ClientAreaAnimation ? MicShape.Seconds
        : Stopwatch.GetElapsedTime(turnedAt).TotalSeconds;

    private double CurrentTarget() => Stopwatch.GetElapsedTime(sampledAt).TotalSeconds <= 0.2 ? target : 0;

    private void Tick(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(tickedAt, now).TotalSeconds;
        tickedAt = now;
        var level = CurrentTarget();
        var previous = history[head];
        // Core peaks arrive at 10 Hz. Ease toward each peak and keep the mockup's decay between samples.
        var next = level >= previous
            ? level + (previous - level) * Math.Exp(-45 * elapsed)
            : Math.Max(level, previous * Math.Pow(0.86, 60 * elapsed));
        if (Math.Abs(level - next) < 0.005) next = level;
        if (level == 0 && next <= Floor) next = 0;
        var changed = Array.Exists(history, value => value != next);
        head = (head + 1) % history.Length;
        history[head] = next;
        var turning = Turned() < MicShape.Seconds + 0.1; // One more frame draws the end of the way.
        if (changed || turning) InvalidateVisual();
        if (!turning && next == 0 && !Array.Exists(history, value => value > 0)) timer.Stop();
    }

    protected override void OnRender(DrawingContext context)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2 / 1.42;
        if (radius <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var thickness = Compact ? 0.085 : Math.Max(0.036, 0.1 * Math.Pow(24.0 / 48, 0.85));
        var rays = Compact ? Small : Large;
        var pen = RoundPen(thickness * radius);
        var still = !SystemParameters.ClientAreaAnimation;
        var turned = Turned();
        var turning = muted || turned < MicShape.Seconds;
        var strokes = Compact ? MicShape.Small : MicShape.Large;
        var cuts = new List<(Point From, Point To, double Share)>();
        var lines = new List<(Point From, Point To, double Opacity)>();
        for (var i = 0; i < rays.Length; i++)
        {
            var ray = rays[i];
            // The crests get the newest level. The spaces between them get older samples.
            var delay = still ? 0 : (1 - ray.Crest) * 0.45 * 8;
            var at = (int)delay;
            var newer = history[(head + history.Length - at) % history.Length];
            var older = history[(head + history.Length - at - 1) % history.Length];
            var level = newer + (older - newer) * (delay - at);
            var half = (0.01 + (0.15 + 0.19 * ray.Crest) * 1.5 * level) / 2;
            if (!turning)
            {
                Draw(ray.Direction, 0.86 - half * 1.25, 0.86 + half * 0.75, pen, level);
                continue;
            }
            var share = MicShape.Share(i, rays.Length, turned, muted);
            var stroke = strokes[i].From(new((float)ray.Direction.X, (float)ray.Direction.Y), 0.86 - half * 0.25, half, share);
            var (from, to) = (Place(stroke.Start), Place(stroke.End));
            if (strokes[i].Cut) cuts.Add((from, to, share));
            else lines.Add((from, to, (level > Floor ? 1 : Dim) * (1 - share) + share));
        }
        if (turning) DrawTurning();
        var tailOpacity = turning ? 1 - MicShape.Ease(muted ? turned / 0.35 : 1 - turned / 0.35) : 1;
        if (tailOpacity > 0)
        {
            context.PushOpacity(tailOpacity);
            var tail = Small[Others ? 9 : 15].Direction;
            Draw(tail, 1.1, 1.16 + 0.15 * history[head],
                RoundPen(radius * (Compact ? 0.11 : Math.Max(0.06, thickness))), history[head] * 0.5);
            context.Pop();
        }

        Point Place(System.Numerics.Vector2 at) => new(center.X + at.X * radius, center.Y + at.Y * radius);

        void DrawTurning()
        {
            var thick = RoundPen(thickness * radius * 1.15);
            // Keep a gap around the crossing line, so that it stays readable over the microphone.
            var gap = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var (from, to, share) in cuts)
                if (share > 0.6)
                    gap.Children.Add(new LineGeometry(from, to).GetWidenedPathGeometry(RoundPen(thickness * radius * 3.4 * share)));
            var whole = new RectangleGeometry(new Rect(-radius, -radius, ActualWidth + 2 * radius, ActualHeight + 2 * radius));
            context.PushClip(gap.Children.Count == 0 ? whole : new CombinedGeometry(GeometryCombineMode.Exclude, whole, gap));
            foreach (var (from, to, opacity) in lines)
            {
                context.PushOpacity(opacity);
                context.DrawLine(thick, from, to);
                context.Pop();
            }
            context.Pop();
            foreach (var (from, to, share) in cuts)
                context.DrawLine(new Pen(share > 0.5 ? Cut : Fill, thickness * radius * (1 + 0.35 * share))
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, from, to);
        }

        void Draw(Vector direction, double inner, double outer, Pen stroke, double level)
        {
            var dim = level <= Floor;
            if (dim) context.PushOpacity(Dim);
            context.DrawLine(stroke, center + direction * (inner * radius), center + direction * (outer * radius));
            if (dim) context.Pop();
        }
    }

    private Pen RoundPen(double width) => new(Fill, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

    private static Ray[] MakeRays(int count) => Enumerable.Range(0, count).Select(i =>
    {
        var angle = 2 * Math.PI * i / count;
        return new Ray(new Vector(Math.Sin(angle), -Math.Cos(angle)), Math.Pow(0.5 + 0.5 * Math.Cos(3 * angle), 1.3));
    }).ToArray();
}
