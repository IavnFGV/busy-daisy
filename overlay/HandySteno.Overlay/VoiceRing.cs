using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// A ring of sound bars that waves like water, swells with the voice and gathers into the logo when the work is done.
/// The bar outside the ring starts from its place in the logo, rides the wave as <see cref="Share"/> grows, colors
/// what it has passed and comes back. It only runs while visible, and stands still when animations are off.
/// </summary>
public sealed class VoiceRing : FrameworkElement
{
    public static readonly DependencyProperty FromProperty = Colored(nameof(From));
    public static readonly DependencyProperty ToProperty = Colored(nameof(To));
    public static readonly DependencyProperty RestProperty = Colored(nameof(Rest));

    private const int LogoBars = 24;
    private const int Bars = 3 * LogoBars; // Every third one stays in the logo.
    private const double TailPlace = 15.0 / LogoBars; // Of the outer bar in the logo, clockwise from the top.
    private const double SoftEdge = 0.07;
    private const double FrameSeconds = 1.0 / 30;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Brush[]? lit;
    private Brush? dim;
    private double drawnAt, shown, voice, target, travelled;
    private double gathered, speed, thinned; // The shape springs, the spare bars just fade.
    private bool running, endless, bothEdges;

    public VoiceRing()
    {
        Loaded += (_, _) =>
        {
            RayMotion.Current.Changed += MotionChanged;
            MotionChanged();
        };
        Unloaded += (_, _) =>
        {
            RayMotion.Current.Changed -= MotionChanged;
            Run(false);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                bothEdges = Random.Shared.Next(2) == 0; // Two kinds of water, a new one every time.
                (shown, gathered, speed, thinned, travelled) = (0, 0, 0, 0, 0);
            }
            MotionChanged();
        };
    }

    private void MotionChanged()
    {
        Run(IsLoaded && IsVisible);
        if (!RayMotion.Current.Allows(RayRole.Wave))
            (shown, gathered, thinned, speed, travelled, voice) =
                (target, target >= 1 && !endless ? 1 : 0, target >= 1 && !endless ? 1 : 0, 0, 0, 0);
        InvalidateVisual();
    }

    /// <summary>Bars are colored from one brush to the other, left to right; the rest use the third.</summary>
    public SolidColorBrush From { get => (SolidColorBrush)GetValue(FromProperty); set => SetValue(FromProperty, value); }
    public SolidColorBrush To { get => (SolidColorBrush)GetValue(ToProperty); set => SetValue(ToProperty, value); }
    public SolidColorBrush Rest { get => (SolidColorBrush)GetValue(RestProperty); set => SetValue(RestProperty, value); }

    /// <summary>The colored part, from 0 to 1. Growth is smooth, a new start is immediate. At 1 the logo gathers.</summary>
    public double Share
    {
        get => target;
        set
        {
            target = value;
            if (value < shown) shown = value;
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
    public void Push(double peak)
    {
        if (RayMotion.Current.Allows(RayRole.Wave))
            voice = Math.Max(voice, SoundState.Loudness(peak));
    }

    private static DependencyProperty Colored(string name) => DependencyProperty.Register(
        name, typeof(SolidColorBrush), typeof(VoiceRing),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender,
            (ring, _) => ((VoiceRing)ring).lit = null));

    private void Run(bool run)
    {
        run &= RayMotion.Current.Allows(RayRole.Wave);
        if (run == running) return;
        running = run;
        if (run)
        {
            drawnAt = clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += Tick;
        }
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
        var goal = target >= 1 && shown > 0.95 && !endless ? 1 : 0;
        // A spring with a small swing at the end, as water settles. Short steps keep it steady.
        for (var i = 0; i < 4; i++)
        {
            speed += (74 * (goal - gathered) - 10 * speed) * passed / 4;
            gathered += speed * passed / 4;
        }
        thinned += (goal - thinned) * (1 - Math.Exp(-5 * passed));
        InvalidateVisual();
    }

    private void MakeBrushes()
    {
        Brush Make(Color color, double opacity)
        {
            var brush = new SolidColorBrush(color) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }
        dim = Make(Rest.Color, 0.35);
        lit = Enumerable.Range(0, Bars).Select(i =>
        {
            var part = (float)(0.5 + 0.5 * Math.Sin(2 * Math.PI * i / Bars));
            return Make(Color.Add(Color.Multiply(From.Color, 1 - part), Color.Multiply(To.Color, part)), 1);
        }).ToArray();
    }

    private const double Empty = 0.64;

    /// <summary>How far from the middle words may go without touching the rays.</summary>
    internal double Hole => Radius * Empty;

    private double Radius => Math.Min(ActualWidth, ActualHeight) / 2 / 1.34;

    /// <summary>Where a bar starts and ends, in radiuses of the logo.</summary>
    private (double Inner, double Outer) Edges(double angle, double time)
    {
        // Slow waves that run around the ring at different speeds and never repeat visibly.
        var wave = 0.5 + 0.22 * Math.Sin(3 * angle + 1.3 * time) + 0.16 * Math.Sin(5 * angle - 1.9 * time)
                       + 0.12 * Math.Sin(2 * angle + 0.7 * time);
        var ripple = 0.6 + 0.4 * Math.Sin(11 * angle + 6 * time);
        var inner = Empty + (bothEdges ? 0.05 * Math.Sin(2 * angle - 1.1 * time) + 0.035 * Math.Sin(3 * angle + 0.8 * time) : 0);
        var outer = Math.Min(inner + 0.06 + 0.36 * wave * wave + 0.2 * voice * ripple, 1.06);
        // The logo: an even circle outside, three crests inside. They keep breathing a little.
        var crest = Math.Pow(0.5 + 0.5 * Math.Cos(3 * angle), 1.3);
        var logo = 1 - (0.15 + (0.19 + 0.015 * Math.Sin(1.6 * time)) * crest);
        return (inner + (logo - inner) * gathered, outer + (1 - outer) * gathered);
    }

    protected override void OnRender(DrawingContext context)
    {
        var radius = Radius;
        if (radius < 20) return;
        if (lit == null) MakeBrushes();
        var still = !RayMotion.Current.Allows(RayRole.Wave);
        if (still) (shown, gathered, thinned) = (target, target >= 1 && !endless ? 1 : 0, target >= 1 && !endless ? 1 : 0);
        var time = still ? 0 : clock.Elapsed.TotalSeconds;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);

        void Bar(Brush brush, double angle, double from, double to, double width, double opacity)
        {
            if (opacity <= 0.01) return;
            var direction = new Vector(Math.Sin(angle), -Math.Cos(angle)) * radius;
            var pen = new Pen(brush, Math.Max(1.5, width * radius)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            context.PushOpacity(opacity);
            context.DrawLine(pen, center + direction * from, center + direction * to);
            context.Pop();
        }

        for (var passed = 0; passed < Bars; passed++)
        {
            var bar = ((int)(TailPlace * Bars) + passed) % Bars;
            var angle = 2 * Math.PI * bar / Bars;
            var stays = bar % (Bars / LogoBars) == 0;
            var width = 0.036 + (stays ? 0.064 * thinned : 0);
            var opacity = stays ? 1 : 1 - thinned;
            var (inner, outer) = Edges(angle, time);
            // Bars at the edge of the colored part fade in instead of switching.
            var edge = Math.Clamp((shown * (1 + SoftEdge) - (double)passed / Bars) / SoftEdge, 0, 1);
            Bar(dim!, angle, inner, outer, width, opacity * (1 - edge));
            Bar(lit![bar], angle, inner, outer, width, opacity * edge);
        }
        var place = (TailPlace + shown + travelled) % 1;
        var end = Edges(2 * Math.PI * place, time).Outer;
        Bar(lit![(int)(place * Bars) % Bars], 2 * Math.PI * place, end + 0.12, end + 0.26, 0.05 + 0.05 * thinned, 1);
    }
}
