using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>When a record may be deleted from inside itself: the same rules as the button of its row.</summary>
internal static class RecordDelete
{
    public static bool Offered(bool past, string? id, bool project, bool busy, bool working) =>
        past && id != null && !project && !busy && !working;

    public static bool Allowed(SavedCall call, string? liveId, bool working, bool separate) =>
        call.Sort != Kinds.Project && call.Project == null && call.Id != liveId && !working && !separate;
}
