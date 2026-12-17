namespace HandySteno.Overlay;

internal readonly record struct ArchiveAnchor(string Call, double Top)
{
    public static ArchiveAnchor? Capture(IEnumerable<(string Call, double Top, double Height)> rows, double viewportHeight)
    {
        foreach (var row in rows)
            if (row.Height > 0 && row.Top + row.Height > 0 && row.Top < viewportHeight)
                return new(row.Call, row.Top);
        return null;
    }

    public double RestoreOffset(double offset, double rowTop) => offset + rowTop - Top;
}
