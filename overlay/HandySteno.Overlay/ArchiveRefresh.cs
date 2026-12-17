namespace HandySteno.Overlay;

internal sealed class ArchiveRefresh
{
    private (string Folder, string? Call, string? State)? requested;
    public bool Pending { get; set; }

    public void Invalidate() => requested = null;

    public bool Take(bool visible, bool busy, string? folder, string? call, string? state)
    {
        if (!visible || busy || folder == null)
        {
            Invalidate();
            return false;
        }
        var current = (folder, call, state);
        if (Pending || requested == current) return false;
        requested = current;
        return true;
    }
}
