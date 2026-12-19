using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace HandySteno.Overlay;

public sealed class MicMark : FrameworkElement
{
    public static readonly DependencyProperty AccentProperty = ColorResource(nameof(Accent));
    public static readonly DependencyProperty OthersProperty = ColorResource(nameof(Others));
    public static readonly DependencyProperty MutedProperty = ColorResource(nameof(Muted));
    public static readonly DependencyProperty CutProperty = ColorResource(nameof(Cut));

    private readonly DispatcherTimer timer = new(DispatcherPriority.Render)
        { Interval = TimeSpan.FromSeconds(1.0 / 30) };
    private MicMarkMotion? motion;

    public MicMark()
    {
        SetResourceReference(AccentProperty, "Accent");
        SetResourceReference(OthersProperty, "SoundOthers");
        SetResourceReference(MutedProperty, "Muted");
        SetResourceReference(CutProperty, "MicCut");
        timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged += MotionChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= MotionChanged;
            timer.Stop();
        };
    }

    public SolidColorBrush Accent { get => (SolidColorBrush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public SolidColorBrush Others { get => (SolidColorBrush)GetValue(OthersProperty); set => SetValue(OthersProperty, value); }
    public SolidColorBrush Muted { get => (SolidColorBrush)GetValue(MutedProperty); set => SetValue(MutedProperty, value); }
    public SolidColorBrush Cut { get => (SolidColorBrush)GetValue(CutProperty); set => SetValue(CutProperty, value); }
    public bool Compact { get; set; }

    internal static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    internal void Use(MicMarkMotion value)
    {
        motion = value;
        Refresh();
    }

    internal void Refresh()
    {
        var now = Now;
        if (!SystemParameters.ClientAreaAnimation) motion?.Finish(now);
        if (IsLoaded && IsVisible && motion?.Moving(now) == true && SystemParameters.ClientAreaAnimation)
            timer.Start();
        else
            timer.Stop();
        if (IsVisible) InvalidateVisual();
    }

    private void MotionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Refresh();
    }

    private static DependencyProperty ColorResource(string name) => DependencyProperty.Register(
        name, typeof(SolidColorBrush), typeof(MicMark),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext context)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2 / 1.35;
        if (radius <= 0 || motion == null || motion.State.Kind == MicMarkKind.None) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var size = Math.Min(ActualWidth, ActualHeight);
        var frame = motion.Frame(Compact ? MicMarkShape.Small : MicMarkShape.Large, Now, SystemParameters.ClientAreaAnimation);
        foreach (var ray in frame)
        {
            if (ray.Ink.Cut <= 0 || ray.Opacity <= 0) continue;
            var middle = center + new Vector(ray.X, ray.Y) * radius;
            var reach = new Vector(Math.Cos(ray.Angle), Math.Sin(ray.Angle)) * (ray.Half * radius);
            MicCutGlow.Draw(context, Cut, middle - reach, middle + reach, ray.Width * radius, size, ray.Opacity * ray.Ink.Cut);
        }
        foreach (var ray in frame)
        {
            if (ray.Opacity <= 0) continue;
            var middle = center + new Vector(ray.X, ray.Y) * radius;
            var reach = new Vector(Math.Cos(ray.Angle), Math.Sin(ray.Angle)) * (ray.Half * radius);
            var pen = new Pen(new SolidColorBrush(ColorOf(ray.Ink)), ray.Width * radius)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            context.PushOpacity(ray.Opacity);
            context.DrawLine(pen, middle - reach, middle + reach);
            context.Pop();
        }
    }

    private Color ColorOf(MicMarkInk ink)
    {
        var accent = Accent.Color;
        var others = Others.Color;
        var muted = Muted.Color;
        var cut = Cut.Color;
        return Color.FromRgb(Channel(accent.R, others.R, muted.R, cut.R), Channel(accent.G, others.G, muted.G, cut.G),
            Channel(accent.B, others.B, muted.B, cut.B));

        byte Channel(byte a, byte o, byte m, byte c) =>
            (byte)Math.Round(a + (o - a) * ink.Others + (m - a) * ink.Muted + (c - a) * ink.Cut);
    }
}
