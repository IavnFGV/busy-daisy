using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// The sign of the play button: six rays as a fan for «Слушать» turn into two bars of three for «Пауза» in 0.35 s
/// (fan, pause and glyphAt from design/recording-window.html). Without animation it shows the end at once.
/// </summary>
internal sealed class PlayGlyph : FrameworkElement
{
    private const double Seconds = .35;
    private static readonly RayStroke[] Fan = Enumerable.Range(0, 6)
        .Select(i => new RayStroke(13.5 + 3.45 * i, 22, Math.PI / 2, 10.5 - 1.85 * i, 2.45)).ToArray();
    private static readonly RayStroke[] Bars = Enumerable.Range(0, 6)
        .Select(i => new RayStroke((i < 3 ? 15 : 29) + (i % 3 - 1) * 1.48, 22, Math.PI / 2, 9, 1.7)).ToArray();
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(PlayGlyph),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private double shown, wanted;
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
        var p = RaySignShape.Smooth(shown);
        var scale = Math.Min(ActualWidth, ActualHeight) / 44;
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
}
