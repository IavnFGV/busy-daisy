namespace HandySteno.Overlay;

internal static class FlightTarget
{
    /// <summary>The button a window came from if it is still on screen, else the tray.</summary>
    internal static FlightBox? Choose(FlightBox? button, FlightBox? tray) => button is { Width: > 0, Height: > 0 } ? button : tray;
}
