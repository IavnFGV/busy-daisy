using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// The logo, alive: bars end on an even circle and the wave goes inwards. The bar outside the circle travels around it
/// with <see cref="Share"/>, colors what it has passed and at 1 is back at its place in the logo. The voice swells the wave. It only runs while visible, and stands still when Windows animations are off.
/// </summary>
public sealed class VoiceRing : FrameworkElement
{
    public static readonly DependencyProperty FromProperty = Colored(nameof(From));
    public static readonly DependencyProperty ToProperty = Colored(nameof(To));
    public static readonly DependencyProperty RestProperty = Colored(nameof(Rest));

    private const int Bars = 24;
    private const int TailBar = 15; // Where the logo has its outer bar, clockwise from the top.
    private const double TailStart = 1.13, TailEnd = 1.27; // In radiuses of the circle.
    private const double FrameSeconds = 1.0 / 30;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Pen[]? lit;
    private Pen? dim;
    private double penWidth, drawnAt, shown, voice, target, travelled;
    private bool running, endless;

    public VoiceRing() => IsVisibleChanged += (_, _) => Run(IsVisible);

    /// <summary>Bars are colored from one brush to the other along the circle; the rest use the third.</summary>
    public SolidColorBrush From { get => (SolidColorBrush)GetValue(FromProperty); set => SetValue(FromProperty, value); }
    public SolidColorBrush To { get => (SolidColorBrush)GetValue(ToProperty); set => SetValue(ToProperty, value); }
    public SolidColorBrush Rest { get => (SolidColorBrush)GetValue(RestProperty); set => SetValue(RestProperty, value); }

    /// <summary>The colored part, from 0 to 1. Growth is smooth, a new start is immediate.</summary>
    public double Share
    {
        get => target;
        set
        {
            target = value;
            if (value < shown || !SystemParameters.ClientAreaAnimation) shown = value;
            InvalidateVisual();
        }
    }

    /// <summary>Work of unknown length: the outer bar keeps going around.</summary>
    public bool Endless
    {
        get => endless;
        set
        {
            endless = value;
            if (!value) travelled = 0;
            InvalidateVisual();
        }
    }

    /// <summary>Takes a loudness peak from 0 to 1.</summary>
    public void Push(double peak) => voice = Math.Max(voice, LevelStrip.Loudness(peak));

    private static DependencyProperty Colored(string name) => DependencyProperty.Register(
        name, typeof(SolidColorBrush), typeof(VoiceRing),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender,
            (ring, _) => ((VoiceRing)ring).lit = null));

    private void Run(bool run)
    {
        run &= SystemParameters.ClientAreaAnimation;
        if (run == running) return;
        running = run;
        if (run) CompositionTarget.Rendering += Tick;
        else CompositionTarget.Rendering -= Tick;
    }

    private void Tick(object? sender, EventArgs e)
    {
        var passed = clock.Elapsed.TotalSeconds - drawnAt;
        if (passed < FrameSeconds) return;
        drawnAt += passed;
        passed = Math.Min(passed, 0.1);
        shown += (target - shown) * (1 - Math.Exp(-5 * passed));
        voice *= Math.Exp(-4 * passed);
        if (endless) travelled = (travelled + passed / 4) % 1;
        InvalidateVisual();
    }

    private void MakePens(double width)
    {
        Pen Make(Color color, double opacity)
        {
            var brush = new SolidColorBrush(color) { Opacity = opacity };
            var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            return pen;
        }
        penWidth = width;
        dim = Make(Rest.Color, 0.35);
        lit = Enumerable.Range(0, Bars).Select(i =>
        {
            var part = (float)(0.5 + 0.5 * Math.Sin(2 * Math.PI * i / Bars)); // From left to right, as in the logo.
            return Make(Color.Add(Color.Multiply(From.Color, 1 - part), Color.Multiply(To.Color, part)), 1);
        }).ToArray();
    }

    protected override void OnRender(DrawingContext context)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2 / (TailEnd + 0.06);
        if (radius < 20) return;
        var width = Math.Max(2, radius * 0.1);
        if (lit == null || width != penWidth) MakePens(width);
        var time = SystemParameters.ClientAreaAnimation ? clock.Elapsed.TotalSeconds : 0;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        for (var passed = 0; passed < Bars; passed++)
        {
            var bar = (TailBar + passed) % Bars;
            var angle = 2 * Math.PI * bar / Bars;
            // Three crests as in the logo, slowly going around.
            var crest = Math.Pow(0.5 + 0.5 * Math.Cos(3 * angle - 0.9 * time), 1.3);
            var ripple = 0.6 + 0.4 * Math.Sin(5 * angle + 6 * time);
            var length = Math.Min(0.15 + 0.19 * crest + 0.2 * voice * ripple, 0.4) * radius;
            var direction = Direction(angle);
            // The bar at the edge of the colored part fades in instead of switching.
            var edge = Math.Clamp(shown * Bars - passed, 0, 1);
            if (edge < 1) context.DrawLine(dim, center + direction * (radius - length), center + direction * radius);
            if (edge <= 0) continue;
            context.PushOpacity(edge);
            context.DrawLine(lit![bar], center + direction * (radius - length), center + direction * radius);
            context.Pop();
        }
        var place = (double)TailBar / Bars + shown + travelled;
        var tail = Direction(2 * Math.PI * place);
        context.DrawLine(lit![(int)Math.Round(place * Bars) % Bars], center + tail * (radius * TailStart), center + tail * (radius * TailEnd));
    }

    private static Vector Direction(double angle) => new(Math.Sin(angle), -Math.Cos(angle));
}
