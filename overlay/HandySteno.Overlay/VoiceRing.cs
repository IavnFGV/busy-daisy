using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// A ring of sound bars. It breathes while waiting, fills with color as <see cref="Share"/> grows
/// and swells with the voice. It only runs while visible, and stands still when Windows animations are off.
/// </summary>
public sealed class VoiceRing : FrameworkElement
{
    public static readonly DependencyProperty FromProperty = Colored(nameof(From));
    public static readonly DependencyProperty ToProperty = Colored(nameof(To));
    public static readonly DependencyProperty RestProperty = Colored(nameof(Rest));

    private const int Bars = 72;
    private const double FrameSeconds = 1.0 / 30;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Pen[]? lit;
    private Pen? dim;
    private double penWidth, drawnAt, shown, voice, target;
    private bool running;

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
            var part = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Bars)); // Meets itself without a seam.
            return Make(Color.Add(Color.Multiply(From.Color, 1 - part), Color.Multiply(To.Color, part)), 1);
        }).ToArray();
    }

    protected override void OnRender(DrawingContext context)
    {
        var outer = Math.Min(ActualWidth, ActualHeight) / 2;
        if (outer < 30) return;
        var width = Math.Max(2, outer / 32);
        if (lit == null || width != penWidth) MakePens(width);
        var inner = outer * 0.58;
        var room = outer - inner - width;
        var time = clock.Elapsed.TotalSeconds;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        for (var i = 0; i < Bars; i++)
        {
            var angle = 2 * Math.PI * i / Bars;
            // Slow waves that run around the ring at different speeds and never repeat visibly.
            var wave = 0.5 + 0.22 * Math.Sin(3 * angle + 1.3 * time) + 0.16 * Math.Sin(5 * angle - 1.9 * time)
                           + 0.12 * Math.Sin(2 * angle + 0.7 * time);
            var ripple = 0.6 + 0.4 * Math.Sin(11 * angle + 6 * time);
            var length = room * Math.Clamp(0.1 + 0.85 * wave * wave + 0.5 * voice * ripple, 0.08, 1);
            var direction = new Vector(Math.Sin(angle), -Math.Cos(angle));
            // The bar at the edge of the colored part fades in instead of switching.
            var edge = Math.Clamp(shown * Bars - i, 0, 1);
            if (edge < 1) context.DrawLine(dim, center + direction * inner, center + direction * (inner + length));
            if (edge <= 0) continue;
            context.PushOpacity(edge);
            context.DrawLine(lit![i], center + direction * inner, center + direction * (inner + length));
            context.Pop();
        }
    }
}
