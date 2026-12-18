using System.IO;
using HandySteno.Client;

namespace HandySteno.Overlay;

internal enum FileAction { None, Stop, Continue, Find }

/// <summary>Words and choices about recordings made from a file on the disk.</summary>
internal static class FileText
{
    /// <summary>What the core reads, in the order shown to the user.</summary>
    internal static readonly string[] Formats = ["MP4", "MKV", "MOV", "WebM", "AVI", "WMV", "M4V", "3GP", "TS", "MPG",
        "WAV", "MP3", "M4A", "AAC", "FLAC", "OGG", "OPUS", "WMA", "AIFF", "AMR"];

    public static string Filter => $"Аудио и видео|{string.Join(";", Formats.Select(format => "*." + format.ToLowerInvariant()))}";

    /// <summary>One file that has been dropped. Either its path or why it does not fit.</summary>
    public static (string? Path, string? Problem) Choose(IReadOnlyList<string> paths, Func<string, bool> isFolder)
    {
        if (paths.Count == 0) return (null, "Это не файл с диска. Сначала сохраните его на компьютер.");
        if (paths.Count > 1) return (null, "Сразу несколько файлов не получится. Перетащите один.");
        if (isFolder(paths[0])) return (null, "Это папка. Перетащите сам файл с записью.");
        var kind = Path.GetExtension(paths[0]).TrimStart('.');
        return Formats.Contains(kind, StringComparer.OrdinalIgnoreCase) ? (paths[0], null)
            : (null, $"Такой файл программа не читает. Подойдут {string.Join(", ", Formats)}.");
    }

    public static string Status(FileWork work)
    {
        var ready = work.DurationS is { } whole
            ? $"{MinutesText.Time(Math.Min(work.ProcessedS, whole))} из {MinutesText.Time(whole)}" : MinutesText.Time(work.ProcessedS);
        var text = work.Stage == "speakers" ? "Текст готов" : work.ProcessedS > 0 ? $"Распознано {ready}" : "";
        // Without its source the rest cannot be transcribed.
        var lost = work.Source?.Error is { } error && error.Message != work.Error?.Message ? " " + error.Message : "";
        return work.State switch
        {
            "waiting" => "Ждёт конца звонка." + (text == "" ? "" : $" {text}."),
            "running" when work.Stage == "loading" => "Загружаем модели",
            "running" when work.Stage == "speakers" => "Текст готов, различаем собеседников",
            "running" => text == "" ? "Готовимся распознавать" : text,
            "paused" when work.Stage == "speakers" => "Остановлено. Текст готов, собеседники ещё не различены." + lost,
            "paused" => (text == "" ? "Остановлено." : $"Остановлено. {text}.") + lost,
            "failed" => (work.Error?.Message ?? "Не удалось распознать файл.") + (text == "" ? "" : $" {text}.") + lost,
            _ => work.Error == null ? "Расшифровка готова" : "Текст готов, но собеседников различить не удалось",
        };
    }

    /// <summary>From 0 to 1. Null when there is nothing to measure.</summary>
    public static double? Share(FileWork work) =>
        work is { State: not "done", Stage: "speech", DurationS: > 0 } ? Math.Clamp(work.ProcessedS / work.DurationS.Value, 0, 1) : null;

    public static FileAction Action(FileWork work) => work switch
    {
        { Active: true } => FileAction.Stop,
        _ when SourceError(work) is { Code: not "offline" } => FileAction.Find,
        { State: "done" } or { Error.Code: "no_audio" } => FileAction.None,
        _ => FileAction.Continue,
    };

    private static FileError? SourceError(FileWork work) => work.Source?.Error ?? (work.Error is
        { Code: "offline" or "missing" or "different_file" or "unreadable" } error ? error : null);

    public static bool CanFind(FileWork work) => !work.Active &&
        (SourceError(work) != null || work is { Source: null, State: "paused" or "failed", Name: not null });

    public static string Name(FileAction action) => action switch
    {
        FileAction.Stop => "Остановить", FileAction.Continue => "Продолжить", FileAction.Find => "Указать файл", _ => "",
    };

    /// <summary>The whole text, or the part that is ready.</summary>
    public static bool CanOpen(FileWork work) => !work.Active && (work.State == "done" || work.ProcessedS > 0);

    /// <summary>Why it cannot be opened now. Null when it can.</summary>
    public static string? Closed(FileWork work) => CanOpen(work) ? null
        : work.Active ? "Файл ещё обрабатывается. Чтобы открыть готовую часть, остановите его." : "Открывать пока нечего: из этого файла ничего не распознано.";

    /// <summary>Why a finished recording cannot be heard here. Null when it can.</summary>
    public static string? Silent(FileWork work, FileError? playback) => (SourceError(work) ?? playback) switch
    {
        { Code: "offline" } => "Исходный файл хранится только в облаке. Текст на месте, а послушать можно будет, когда файл скачается.",
        { Code: "missing" } => "Исходный файл переехал или удалён. Текст на месте, послушать нельзя.",
        { Code: "different_file" } => "Исходный файл с тех пор изменился. Текст на месте, послушать нельзя.",
        { Code: "format" } => "Такой звук программа пока не проигрывает. Послушать можно в обычном проигрывателе.",
        { } error => $"{error.Message} Текст на месте, послушать нельзя.",
        null => null,
    };
}
