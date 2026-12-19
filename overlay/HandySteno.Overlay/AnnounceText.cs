namespace HandySteno.Overlay;

/// <summary>What a live region has to say: only news, never the same text twice.</summary>
internal static class AnnounceText
{
    /// <summary>True when <paramref name="news"/> differs from the text told before.</summary>
    public static bool Fresh(string? news, string? told) => (news ?? "") != (told ?? "");
}
