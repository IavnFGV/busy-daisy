using System.Windows;
using System.Windows.Media;
using BusyGarden.Motion.Data;
using BusyGarden.Wpf;

namespace HandySteno.Overlay;

/// <summary>What flies between windows: an icon of a button that opens into the flower of the header. The flight itself sets its place and Morph.</summary>
internal sealed class FlightSign : FrameworkElement
{
    private readonly RayPainter painter = new();
    private string? icon;
    private double morph = 1;

    /// <summary>Null is the flower itself.</summary>
    internal string? Icon { get => icon; set { icon = value; InvalidateVisual(); } }

    /// <summary>0 is the icon, 1 the flower.</summary>
    internal double Morph { get => morph; set { morph = value; InvalidateVisual(); } }

    protected override void OnRender(DrawingContext canvas)
    {
        if (Theme.Current is not { } theme) return;
        Color Find(string key) => (TryFindResource(key) as SolidColorBrush)?.Color ?? System.Windows.Media.Colors.Gray;
        var share = icon == null ? 1 : morph;
        var drawing = icon == null ? null : Icons.Get(icon);
        var rays = drawing == null ? BusyGarden.Motion.RaySignShape.Of(theme.Flower, theme.Flower.IconRays)
            : BusyGarden.Motion.MenuIconMorph.Frame(theme.Flower, drawing, share);
        // The tail of the flower needs room that an icon does not: the same as in FlowerSign, so nothing jumps at the end.
        var box = new Rect(RenderSize);
        var pad = Math.Min(box.Width, box.Height) * .12 * share;
        box.Inflate(-pad, -pad);
        painter.Draw(canvas, box, rays, (Find("SignFirst"), Find("SignSecond"), Find("Hero")), Find(drawing?.Color?.ToString() ?? "Ink"), thinnest: 1.5 - .5 * share);
    }
}
