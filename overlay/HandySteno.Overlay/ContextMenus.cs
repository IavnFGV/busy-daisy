using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace HandySteno.Overlay;

internal static class ContextMenus
{
    // The menu template reserves eight points around the card for its shadow.
    private const double ShadowInset = 8;

    internal static ContextMenu Create(FrameworkElement target, bool keyboard = false, Point? position = null)
    {
        var anchor = keyboard ? new Point(0, target.ActualHeight) : position ?? Mouse.GetPosition(target);
        var screen = target.PointToScreen(anchor);
        var monitor = Native.FlightMonitors().FirstOrDefault(m => m.Screen.Contains((int)screen.X, (int)screen.Y));
        var work = monitor.Work;
        var topLeft = target.PointFromScreen(new Point(work.Left, work.Top));
        var bottomRight = target.PointFromScreen(new Point(work.Right, work.Bottom));
        return new ContextMenu
        {
            PlacementTarget = target,
            Placement = PlacementMode.Custom,
            PlacementRectangle = new Rect(anchor, new Size(0, 0)),
            CustomPopupPlacementCallback = (popup, _, _) =>
            {
                var x = MenuPlacement.Axis(anchor.X, anchor.X, popup.Width - 2 * ShadowInset, topLeft.X + ShadowInset, bottomRight.X - ShadowInset);
                var y = MenuPlacement.Axis(anchor.Y, keyboard ? 0 : anchor.Y, popup.Height - 2 * ShadowInset, topLeft.Y + ShadowInset, bottomRight.Y - ShadowInset);
                return [new CustomPopupPlacement(new Point(x - anchor.X - ShadowInset, y - anchor.Y - ShadowInset), PopupPrimaryAxis.None)];
            }
        };
    }

    internal static ContextMenu ForButton(FrameworkElement target) => Create(target, keyboard: !target.IsMouseOver);
}
