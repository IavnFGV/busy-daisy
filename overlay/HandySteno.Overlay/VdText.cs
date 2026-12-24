using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about moving the records of Video Descriptor, without the window.</summary>
internal static class VdText
{
    public static string Offer => Speech.Text("vd.there-are-video-descriptor-recordings") +
                                Speech.Text("vd.will-move-to-busy-daisy");
    public static string Working => Speech.Text("vd.moving-the-video-descriptor-recordings");

    public static bool Offered(CallClient client) => client.VdImport is { Found: true, Offered: false } && client.Recordings != null;

    /// <summary>"Перенесено 12 записей и 1 проект. Не перенесено 2: …". Every failure keeps its reason, the end says what to do next.</summary>
    public static string Report(VdReport report)
    {
        var lines = new List<string>();
        if (report.Folder is { Length: > 0 } source) lines.Add(Speech.Text("vd.the-recordings-were-taken", source));
        if (report.Moved == 0 && report.Projects == 0)
            lines.Add(report.Failed.Count == 0
                ? report.Before > 0 ? Speech.Text("vd.no-new-recordings-everything-has") : Speech.Text("vd.there-are-no-recordings")
                : Speech.Text("vd.nothing-was-moved"));
        else
        {
            var moved = Speech.Many("vd.moved", report.Moved);
            if (report.Projects > 0) moved += Speech.Many("vd.and-projects", report.Projects);
            lines.Add(moved + ".");
        }
        if (report.Failed.Count > 0)
        {
            lines.Add(Speech.Text("vd.not-moved", report.Failed.Count));
            lines.AddRange(report.Failed.Select(item => $"{CallsText.Quoted(item.Title)} — {item.Reason}"));
        }
        lines.AddRange(report.Notes.Select(item => $"{CallsText.Quoted(item.Title)}: {item.Reason}"));
        lines.Add(Next(report));
        return string.Join("\n", lines);
    }

    /// <summary>
    /// What to do with Video Descriptor now. Its records usually lie inside its own installation,
    /// so they may go with it: a copy of the folder comes first.
    /// </summary>
    public static string Next(VdReport report)
    {
        if (report.Failed.Count > 0)
        {
            var cloud = report.Failed.Any(item => item.Reason.StartsWith(Speech.Text("vd.the-file-is-only"), StringComparison.Ordinal));
            return Speech.Text("vd.do-not-delete-video-descriptor") +
                   (cloud ? Speech.Text("vd.files-that-are-only") : "") +
                   Speech.Text("vd.you-can-repeat-the-move");
        }
        var folder = report.Folder is { Length: > 0 } path ? path : Speech.Text("vd.with-the-video-descriptor-recordings");
        return Speech.Text("vd.all-recordings-are-moved-before", folder);
    }
}
