using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about moving the records of Video Descriptor, without the window.</summary>
internal static class VdText
{
    public const string Offer = "На компьютере есть записи Video Descriptor. Перенести их сюда? Текст, собеседники, конспекты и проекты " +
                                "перейдут в Стенограф, исходные файлы останутся на месте. Папка Video Descriptor не изменится.";
    public const string Working = "Переносим записи Video Descriptor…";

    public static bool Offered(CallClient client) => client.VdImport is { Found: true, Offered: false } && client.Recordings != null;

    /// <summary>"Перенесено 12 записей и 1 проект. Не перенесено 2: …". Every failure keeps its reason.</summary>
    public static string Report(VdReport report)
    {
        var lines = new List<string>();
        if (report.Moved == 0 && report.Projects == 0)
            lines.Add(report.Failed.Count == 0
                ? report.Before > 0 ? "Новых записей нет: всё уже перенесено." : "В Video Descriptor нет записей."
                : "Ничего не перенесено.");
        else
        {
            var moved = $"Перенесено {report.Moved} {MinutesText.Plural(report.Moved, "запись", "записи", "записей")}";
            if (report.Projects > 0) moved += $" и {report.Projects} {MinutesText.Plural(report.Projects, "проект", "проекта", "проектов")}";
            lines.Add(moved + ".");
        }
        if (report.Failed.Count > 0)
        {
            lines.Add($"Не перенесено {report.Failed.Count}:");
            lines.AddRange(report.Failed.Select(item => $"«{item.Title}» — {item.Reason}"));
        }
        lines.AddRange(report.Notes.Select(item => $"«{item.Title}»: {item.Reason}"));
        return string.Join("\n", lines);
    }
}
