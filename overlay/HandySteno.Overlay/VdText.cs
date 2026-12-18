using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about moving the records of Video Descriptor, without the window.</summary>
internal static class VdText
{
    public const string Offer = "На компьютере есть записи Video Descriptor. Перенести их сюда? Текст, собеседники, конспекты и проекты " +
                                "перейдут в Стенограф, исходные файлы останутся на месте. Папка Video Descriptor не изменится.";
    public const string Working = "Переносим записи Video Descriptor…";

    public static bool Offered(CallClient client) => client.VdImport is { Found: true, Offered: false } && client.Recordings != null;

    /// <summary>"Перенесено 12 записей и 1 проект. Не перенесено 2: …". Every failure keeps its reason, the end says what to do next.</summary>
    public static string Report(VdReport report)
    {
        var lines = new List<string>();
        if (report.Folder is { Length: > 0 } source) lines.Add($"Записи взяты из папки {source}");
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
            var cloud = report.Failed.Any(item => item.Reason.StartsWith("Файл только в облаке", StringComparison.Ordinal));
            return "Не удаляйте Video Descriptor, пока не перенесены остальные записи." +
                   (cloud ? " Файлы, которые лежат только в облаке, сначала скачайте, потом повторите перенос в настройках." : "") +
                   " Перенос можно повторить в настройках: уже перенесённое не повторится.";
        }
        var folder = report.Folder is { Length: > 0 } path ? path : "с записями Video Descriptor";
        return $"Все записи перенесены. Перед удалением Video Descriptor сохраните копию папки {folder}: при удалении программы она может пропасть. Сами видео не пострадают.";
    }
}
