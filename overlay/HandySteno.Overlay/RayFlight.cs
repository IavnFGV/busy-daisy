using HandySteno.Motion;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>The grass of the player in the coordinates of a layer: where its ground starts, how tall and what color each blade is, how much of its top is seen.</summary>
internal sealed record RayGrass(Point Ground, double Span, double[] Tips, Color[] Colors, double[] Tops);

/// <summary>
/// A layer over the whole window where the ring of a recording flies into the line of the player: <see cref="RayUnroll"/>.
/// It draws only during the flight and lets the mouse through.
/// </summary>
internal sealed class RayFlight : FrameworkElement
{
    private static readonly string[] Keys = ["Surface", "Muted", "Accent", "SoundOthers", "Ink",
        "Speaker1", "Speaker2", "Speaker3", "Speaker4", "Speaker5", "Speaker6"];
    private static readonly Dictionary<string, DependencyProperty> Colors = Keys.ToDictionary(key => key, key =>
        DependencyProperty.Register(key + "Color", typeof(Brush), typeof(RayFlight), new FrameworkPropertyMetadata(Brushes.Gray)));
    private readonly Stopwatch clock = new();
    private RayTurn? last;
    private Flight? flight;
    private bool reverse;
    private bool unroll;
    private TaskCompletionSource? completed;

    public RayFlight()
    {
        IsHitTestVisible = false;
        foreach (var key in Keys) SetResourceReference(Colors[key], key);
    }

    /// <summary>From 0 to 1 while flying: the window fades the player in with it.</summary>
    public event Action<double>? Moved;

    public bool Flying => flight != null;
    public bool Unrolling => Flying && unroll;
    public Task Completion => completed?.Task ?? Task.CompletedTask;

    /// <param name="center">Where the ring starts, in the coordinates of this layer.</param>
    /// <param name="grass">The scale of the player, found again each frame: the window may still be laying out.</param>
    public void Start(Point center, double radius, IReadOnlyList<RaySpeakerPart> speakers, Func<RayGrass?> grass, bool reverse = false,
        Func<(double X, Color Fill)?>? knob = null, Func<Point?>? waiting = null)
    {
        Stop();
        if (!RayMotion.Current.Allows(RayRole.Morph)) return;
        var turn = reverse && last is { } opened ? opened : RayUnroll.Choose(last, Random.Shared);
        last = turn;
        this.reverse = reverse;
        unroll = waiting == null;
        completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        flight = new Flight(turn, center, radius, new RaySignState { Speakers = speakers }, grass, knob, waiting);
        clock.Restart();
        (played, lastFrame) = (0, null);
        CompositionTarget.Rendering += Tick;
        Moved?.Invoke(reverse ? 1 : 0);
        InvalidateVisual();
    }

    public void Stop()
    {
        if (flight == null) return;
        flight = null;
        CompositionTarget.Rendering -= Tick;
        Moved?.Invoke(reverse && RayMotion.Current.Allows(RayRole.Morph) ? 0 : 1);
        completed?.TrySetResult();
        InvalidateVisual();
    }

    // Time of the flight itself: it starts at the first drawn frame and a late frame does not skip a part of the way.
    private double played;
    private TimeSpan? lastFrame;
    private double Raw => played / RayUnroll.Seconds;
    private double Progress => Held ?? (reverse ? 1 - Raw : Raw);
    /// <summary>Stops the flight at one moment: only for pictures of the demo.</summary>
    internal double? Held { get; set; }

    private void Tick(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs rendering ? rendering.RenderingTime : clock.Elapsed;
        if (lastFrame is { } before && now > before) played += Math.Min((now - before).TotalSeconds, 1 / 30.0);
        lastFrame = now;
        if (Raw >= 1 && Held == null || !IsVisible || flight?.Grass() == null || !RayMotion.Current.Allows(RayRole.Morph)) Stop();
        else
        {
            Moved?.Invoke(Progress);
            InvalidateVisual();
        }
    }

    private uint Argb(string key) => GetValue(Colors[key]) is SolidColorBrush { Color: var c }
        ? (uint)c.A << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B : 0xff808080;

    protected override void OnRender(DrawingContext context)
    {
        if (flight is not { } f || f.Grass() is not { } grass) return;
        var palette = RayPalette.Make(Argb("Surface"), Argb("Muted"), Argb("Accent"), Argb("SoundOthers"), Argb("Ink"),
            Enumerable.Range(1, 6).Select(i => Argb($"Speaker{i}")).ToArray());
        if (f.Waiting != null)
        {
            if (f.Waiting() is not { } destination) return;
            var travel = RaySignShape.Smooth(Progress);
            var center = f.Center + (destination - f.Center) * travel;
            var radius = f.Radius + (8 - f.Radius) * travel;
            var rays = RaySignShape.Ring(RaySignShape.LogoBars);
            for (var i = 0; i < rays.Length; i++)
            {
                var ray = rays[i];
                var color = palette.Speaker(f.Speakers.SpeakerAt((double)i / rays.Length)).Mix(palette.Accent, travel);
                Stroke(context, ray with { X = center.X + ray.X * radius, Y = center.Y + ray.Y * radius,
                    Half = ray.Half * radius, Width = ray.Width * radius }, color, 1);
            }
            return;
        }
        var place = new UnrollPlace(f.Center.X, f.Center.Y, grass.Ground.Y - 8, ActualHeight, grass.Ground.X, grass.Span, grass.Tips.Length, 1.4,
            f.Knob?.Invoke() is { } at ? at.X : null);
        var frame = RayUnroll.At(f.Turn, Progress, place, f.Radius,
            u => Math.Max(.05, grass.Tips[Math.Clamp((int)(u * grass.Tips.Length), 0, grass.Tips.Length - 1)] / 2));
        var p = frame.Progress;
        var lean = RaySignShape.Smooth(Math.Clamp((p - .8) / .2, 0, 1));
        // Rays of one color, opacity and width go into one figure: a dozen draws a frame instead of hundreds.
        var groups = new Dictionary<(uint Argb, int Opacity, int Width), List<(RayStroke Ray, double Lean)>>();
        for (var i = 0; i < frame.Rays.Length; i++)
        {
            var u = frame.U[i];
            var own = palette.Speaker(f.Speakers.SpeakerAt(f.Turn == RayTurn.Roll ? 1 - u : u));
            var blade = grass.Colors[i];
            var ray = frame.Rays[i];
            var opacity = ray.Opacity;
            if (opacity <= .01 || ray.Width <= 0) continue;
            var color = own.Mix(RayColor.FromArgb(0xff000000 | (uint)blade.R << 16 | (uint)blade.G << 8 | blade.B), p).ToArgb();
            // The tips of the grass lean by turns, and so do the rays at the end.
            var tip = grass.Tips[i] < 5 ? 0 : (i % 2 == 0 ? .7 : -.7) * lean;
            var top = grass.Tips[i] <= GrassPlan.Stubble ? 1 : 1 + (grass.Tops[i] - 1) * lean;
            Add(ray, tip, opacity * top);
            if (top >= 1 || ray.Half <= GrassPlan.Stubble / 2) continue;
            // What has been played lands mown: a pale blade and its stubble.
            var up = new Vector(Math.Cos(ray.Angle), Math.Sin(ray.Angle));
            if (up.Y > 0) up = -up;
            var low = new Point(ray.X, ray.Y) - up * (ray.Half - GrassPlan.Stubble / 2);
            Add(ray with { X = low.X, Y = low.Y, Half = GrassPlan.Stubble / 2 }, tip * GrassPlan.Stubble / grass.Tips[i], opacity);

            void Add(RayStroke stroke, double leaning, double seen)
            {
                var key = (color, (int)Math.Round(seen * 255), (int)Math.Round(stroke.Width * 20));
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
                list.Add((stroke, leaning));
            }
        }
        foreach (var ((argb, opacity, width), rays) in groups)
        {
            var geometry = new StreamGeometry();
            using (var figure = geometry.Open())
                foreach (var (ray, tip) in rays)
                {
                    var reach = new Vector(Math.Cos(ray.Angle), Math.Sin(ray.Angle)) * ray.Half;
                    var middle = new Point(ray.X, ray.Y);
                    if (reach.Y > 0) reach = -reach;
                    figure.BeginFigure(middle - reach, false, false);
                    figure.LineTo(middle + reach + new Vector(tip, 0), true, false);
                }
            geometry.Freeze();
            context.DrawGeometry(null, MakePen(argb, opacity / 255.0, width / 20.0), geometry);
        }
        // The tail lands as the knob of the player and takes its color.
        var tail = f.Knob?.Invoke() is { Fill: var fill } ? RayColor.FromArgb(0xff000000 | (uint)fill.R << 16 | (uint)fill.G << 8 | fill.B)
            : palette.Speaker(f.Speakers.SpeakerAt(.6));
        var surface = RayColor.FromArgb(Argb("Surface"));
        Stroke(context, frame.Tail with { Width = frame.Tail.Width + 4 }, surface, RaySignShape.Smooth(Math.Clamp((p - .85) / .15, 0, 1)));
        Stroke(context, frame.Tail, tail, 1);
    }

    private static void Stroke(DrawingContext context, RayStroke s, RayColor color, double opacity)
    {
        if (opacity <= .01 || s.Width <= 0) return;
        var pen = MakePen(color.ToArgb(), opacity, s.Width);
        var reach = new Vector(Math.Cos(s.Angle), Math.Sin(s.Angle)) * s.Half;
        var middle = new Point(s.X, s.Y);
        context.DrawLine(pen, middle - reach, middle + reach);
    }

    private static Pen MakePen(uint argb, double opacity, double width)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)) { Opacity = opacity };
        brush.Freeze();
        var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private sealed record Flight(RayTurn Turn, Point Center, double Radius, RaySignState Speakers, Func<RayGrass?> Grass,
        Func<(double X, Color Fill)?>? Knob, Func<Point?>? Waiting);
}
