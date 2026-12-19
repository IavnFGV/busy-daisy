using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>Draws a static <see cref="MenuIcon"/> from rays, with its tail in the sign color.</summary>
public sealed class MenuIconView : FrameworkElement
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(MenuIcon), typeof(MenuIconView),
        new FrameworkPropertyMetadata(MenuIcon.Record, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(MenuIconView),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TailInkProperty = DependencyProperty.Register(
        nameof(TailInk), typeof(Brush), typeof(MenuIconView),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly object? defaultInk;

    public MenuIconView()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SetResourceReference(InkProperty, "Ink");
        // SetResourceReference stores a local expression; keep it to tell the default from an explicit Ink.
        defaultInk = ReadLocalValue(InkProperty);
        SetResourceReference(TailInkProperty, "Accent");
    }

    public MenuIcon Icon { get => (MenuIcon)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Brush TailInk { get => (Brush)GetValue(TailInkProperty); set => SetValue(TailInkProperty, value); }

    protected override void OnRender(DrawingContext context)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2 / 1.3;
        if (radius <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var localInk = ReadLocalValue(InkProperty);
        var useRecord = Icon == MenuIcon.Record &&
            (ReferenceEquals(localInk, defaultInk) || localInk == DependencyProperty.UnsetValue);
        var record = useRecord ? TryFindResource("Record") as Brush ?? Brushes.Red : null;
        var (body, tail) = record != null ? (record, record) : (Ink, TailInk);
        var strokes = MenuIconShape.Strokes(Icon);
        for (var i = 0; i < strokes.Length; i++)
        {
            var s = strokes[i];
            if (s.Opacity <= .01 || s.Width <= 0) continue;
            var middle = center + new Vector(s.X, s.Y) * radius;
            var reach = new Vector(Math.Cos(s.Angle), Math.Sin(s.Angle)) * (s.Half * radius);
            var pen = new Pen(i == strokes.Length - 1 ? tail : body, Math.Max(1.5, s.Width * radius))
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (pen.CanFreeze) pen.Freeze();
            if (s.Opacity < 1) context.PushOpacity(s.Opacity);
            context.DrawLine(pen, middle - reach, middle + reach);
            if (s.Opacity < 1) context.Pop();
        }
    }
}
