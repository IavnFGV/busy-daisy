using System.Windows;
using System.Windows.Controls;

namespace HandySteno.Overlay;

/// <summary>
/// The buttons of a header in one line. In a narrow window the signs give up the empty room beside them, and the words stay whole.
/// The buttons with signs have no side padding of their own: it is here.
/// </summary>
public sealed class SnugRow : Panel
{
    private const double Beside = 20;
    private double beside = Beside;

    private static bool Sign(UIElement child) => child is Button { Content: not (string or null) };

    private double Wide(UIElement child) => child.DesiredSize.Width + (Sign(child) ? beside : 0);

    protected override Size MeasureOverride(Size room)
    {
        foreach (UIElement child in InternalChildren) child.Measure(new Size(double.PositiveInfinity, room.Height));
        var shown = InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToList();
        var free = room.Width - shown.Sum(child => child.DesiredSize.Width);
        beside = Math.Clamp(Math.Floor(free / Math.Max(1, shown.Count(Sign))), 0, Beside);
        return new Size(Math.Min(room.Width, shown.Sum(Wide)), shown.Select(child => child.DesiredSize.Height).DefaultIfEmpty().Max());
    }

    protected override Size ArrangeOverride(Size size)
    {
        double at = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Arrange(new Rect(at, 0, Wide(child), size.Height));
            at += Wide(child);
        }
        return size;
    }
}
