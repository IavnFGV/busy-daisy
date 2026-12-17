using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>Placeholder: the animation comes from design/. Now it is a still microphone with a question mark.</summary>
public sealed class MicMark : FrameworkElement
{
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(MicMark),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Geometry Shape = Geometry.Parse(
        "M9,4 A4,4 0 0 1 17,4 V13 A4,4 0 0 1 9,13 Z M5,12 A8,8 0 0 0 21,12 M13,20 V25 M9,25 H17 " +
        "M24,5 A3.5,3.5 0 1 1 28,8.5 V11 M28,15 V15.1");

    public MicMark() => (Width, Height) = (32, 28);

    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        var pen = new Pen(Stroke, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        drawing.DrawGeometry(null, pen, Shape);
    }
}
