using HandySteno.Client;

namespace HandySteno.Overlay;

internal static class ProjectTimeline
{
    public static double Preserve(IReadOnlyList<SavedCall> previous, IReadOnlyList<SavedCall> next, double position)
    {
        var old = At(previous, position);
        var kept = next.FirstOrDefault(item => item.Id == old?.Id);
        return old != null && kept != null ? Math.Clamp(kept.StartS + position - old.StartS, kept.StartS, kept.EndS) : 0;
    }

    public static SavedCall? At(IReadOnlyList<SavedCall> items, double seconds) =>
        items.FirstOrDefault(item => item.EndS > item.StartS && seconds >= item.StartS && seconds < item.EndS)
        ?? (items.Count > 0 && seconds >= items[^1].EndS ? items[^1] : null);
}
