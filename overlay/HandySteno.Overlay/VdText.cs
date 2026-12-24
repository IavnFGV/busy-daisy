using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about moving the records of Video Descriptor, without the window.</summary>
internal static class VdText
{
    public static string Offer => Speech.Of("На компьютере есть записи Video Descriptor. Перенести их сюда? Текст, собеседники, конспекты и проекты ", "There are Video Descriptor recordings on this computer. Bring them here? Texts, speakers, summaries and projects ") +
                                Speech.Of("перейдут в Ромашку, исходные файлы останутся на месте. Папка Video Descriptor не изменится.", "will move to Busy Daisy, the original files will stay in place. The Video Descriptor folder will not change.");
    public static string Working => Speech.Of("Переносим записи Video Descriptor…", "Moving the Video Descriptor recordings…");

    public static bool Offered(CallClient client) => client.VdImport is { Found: true, Offered: false } && client.Recordings != null;

    /// <summary>"Перенесено 12 записей и 1 проект. Не перенесено 2: …". Every failure keeps its reason, the end says what to do next.</summary>
    public static string Report(VdReport report)
    {
        var lines = new List<string>();
        if (report.Folder is { Length: > 0 } source) lines.Add(Speech.Of($"Записи взяты из папки {source}", $"The recordings were taken from the folder {source}"));
        if (report.Moved == 0 && report.Projects == 0)
            lines.Add(report.Failed.Count == 0
                ? report.Before > 0 ? Speech.Of("Новых записей нет: всё уже перенесено.", "No new recordings: everything has already been moved.") : Speech.Of("В Video Descriptor нет записей.", "There are no recordings in Video Descriptor.")
                : Speech.Of("Ничего не перенесено.", "Nothing was moved."));
        else
        {
            var moved = Speech.Of($"Перенесено {report.Moved} {MinutesText.Plural(report.Moved, "запись", "записи", "записей")}", $"Moved {report.Moved} {(report.Moved == 1 ? "recording" : "recordings")}");
            if (report.Projects > 0) moved += Speech.Of($" и {report.Projects} {MinutesText.Plural(report.Projects, "проект", "проекта", "проектов")}", $" and {report.Projects} {(report.Projects == 1 ? "project" : "projects")}");
            lines.Add(moved + ".");
        }
        if (report.Failed.Count > 0)
        {
            lines.Add(Speech.Of($"Не перенесено {report.Failed.Count}:", $"Not moved {report.Failed.Count}:"));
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
            var cloud = report.Failed.Any(item => item.Reason.StartsWith(Speech.Of("Файл только в облаке", "The file is only in the cloud"), StringComparison.Ordinal));
            return Speech.Of("Не удаляйте Video Descriptor, пока не перенесены остальные записи.", "Do not delete Video Descriptor until the remaining recordings are moved.") +
                   (cloud ? Speech.Of(" Файлы, которые лежат только в облаке, сначала скачайте, потом повторите перенос в настройках.", " Files that are only in the cloud must be downloaded first, then repeat the move in the settings.") : "") +
                   Speech.Of(" Перенос можно повторить в настройках: уже перенесённое не повторится.", " You can repeat the move in the settings: what was already moved is not repeated.");
        }
        var folder = report.Folder is { Length: > 0 } path ? path : Speech.Of("с записями Video Descriptor", "with the Video Descriptor recordings");
        return Speech.Of($"Все записи перенесены. Перед удалением Video Descriptor сохраните копию папки {folder}: при удалении программы она может пропасть. Сами видео не пострадают.", $"All recordings are moved. Before you delete Video Descriptor, keep a copy of the folder {folder}: it may be lost when the program is removed. The videos themselves are safe.");
    }
}
