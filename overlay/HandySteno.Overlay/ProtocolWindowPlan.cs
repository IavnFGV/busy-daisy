namespace HandySteno.Overlay;

public sealed record ProtocolPlace(double Left, double Top, double Width, double Height, bool Maximized);

internal static class ProtocolWindowPlan
{
    internal const double MinWidth = 340, MinHeight = 320;

    internal static ProtocolPlace Place(ProtocolPlace? saved, double workWidth, double workHeight) =>
        saved is { } place
            ? place with { Width = Math.Max(MinWidth, place.Width), Height = Math.Max(MinHeight, place.Height) }
            : new(double.NaN, double.NaN, Math.Max(MinWidth, Math.Min(620, workWidth - 40)),
                Math.Max(MinHeight, Math.Min(680, workHeight - 40)), false);

    internal static bool KeepOpen(bool sameRecord, bool recordPage, bool past) => sameRecord && recordPage && past;
}
