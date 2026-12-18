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

    /// <summary>
    /// Files that have been dropped or chosen. Taken go to the core, Refused are names of those that do not fit.
    /// Problem says why nothing has been taken.
    /// </summary>
    public static (IReadOnlyList<string> Taken, IReadOnlyList<string> Refused, string? Problem) Choose(
        IReadOnlyList<string> paths, Func<string, bool> isFolder)
    {
        if (paths.Count == 0) return ([], [], "Это не файл с диска. Сначала сохраните его на компьютер.");
        var taken = paths.Where(path => !isFolder(path) && Readable(path)).ToList();
        var refused = paths.Except(taken).Select(path => Path.GetFileName(path.TrimEnd('\\', '/'))).ToList();
        if (taken.Count > 0) return (taken, refused, null);
        if (paths.Count > 1) return ([], refused, $"Ни один файл не подошёл. Подойдут {string.Join(", ", Formats)}.");
        return ([], refused, isFolder(paths[0]) ? "Это папка. Перетащите сами файлы с записями."
            : $"Такой файл программа не читает. Подойдут {string.Join(", ", Formats)}.");
    }

    private static bool Readable(string path) => Formats.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase);

    /// <summary>What to do after the core has taken files: open one, tell in a strip, or say why nothing came of it.</summary>
    public static ImportOutcome Outcome(IReadOnlyList<ImportedFile> files, IReadOnlyList<string> refused)
    {
        var made = files.Where(file => file.Call != null).ToList();
        var same = files.Where(file => file.Call == null && file.Same != null).ToList();
        var bad = files.Where(file => file.Call == null && file.Same == null)
            .Select(file => Path.GetFileName(file.Path)).Concat(refused).ToList();
        if (files.Count + refused.Count == 1)
            return files is [{ } one] && (one.Call ?? one.Same) is { } call
                ? new(call, one.Same != null, null, one.Same != null ? "Этот файл уже открывали" : null)
                : new(null, false, null, files is [{ Error.Message: { } message }] ? message : "Файл не подошёл.");
        if (made.Count + same.Count == 0)
            return new(null, false, null, $"Ни один файл не подошёл: {string.Join(", ", bad)}.");
        var said = new List<string>();
        if (made.Count > 0)
            said.Add($"Добавлено: {made.Count} {MinutesText.Plural(made.Count, "файл", "файла", "файлов")}. Распознаем по очереди");
        if (same.Count > 0) said.Add($"Уже открывали: {string.Join(", ", same.Select(file => Path.GetFileName(file.Path)))}");
        if (bad.Count > 0) said.Add($"{(bad.Count == 1 ? "Не подошёл" : "Не подошли")}: {string.Join(", ", bad)}");
        return new(null, false, string.Join(". ", said), null);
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

    /// <summary>The heading under the big sign while a file is opened.</summary>
    /// <param name="call">A call is being recorded: files wait for its end.</param>
    public static string Stage(FileWork work, bool call) => work switch
    {
        { State: "failed" } => "Не распозналось",
        { State: "paused" } => "Остановлено",
        { State: "waiting" } => call ? "Ждёт конца звонка" : "Ждёт очереди",
        { State: "done" } => "Готово",
        { Stage: "loading" } => "Загружаем модели",
        { Stage: "speakers" } => "Разбираемся, кто говорит",
        { ProcessedS: <= 0 } => "Читаем файл",
        _ => "Распознаём речь",
    };

    /// <summary>The line under the heading. No time to the end: the core does not know it.</summary>
    public static string Detail(FileWork work, bool call)
    {
        var lost = work.Source?.Error is { } error && error.Message != work.Error?.Message ? " " + error.Message : "";
        var ready = work.DurationS is { } whole
            ? $"Распознано {MinutesText.Time(Math.Min(work.ProcessedS, whole))} из {MinutesText.Time(whole)}"
            : $"Распознано {MinutesText.Time(work.ProcessedS)}";
        return work switch
        {
            { State: "failed" } => (work.Error?.Message ?? "Не удалось распознать файл.") + lost,
            { State: "paused" } => "Готовое сохранено, можно продолжить с этого места." + lost,
            { State: "waiting" } => call ? "Начнём после звонка." : "Начнём, как только закончим предыдущий файл.",
            { State: "done" } => "",
            { Stage: "speakers" } => "Текст готов, его можно читать. Голоса разбираются вторым проходом.",
            { Stage: "speech", ProcessedS: > 0 } => ready,
            _ => "",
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


    /// <summary>Why a finished recording cannot be heard here. Null when it can.</summary>
    public static string? Silent(FileWork work, FileError? playback) => (SourceError(work) ?? playback) switch
    {
        { Code: "offline" } => "Исходный файл хранится только в облаке. Текст на месте, а послушать можно будет, когда файл скачается.",
        { Code: "missing" } => "Исходный файл переехал или удалён. Текст на месте, послушать нельзя.",
        { Code: "different_file" } => "Исходный файл с тех пор изменился. Текст на месте, послушать нельзя.",
        { Code: "format" } => null, // Windows plays such files: the player tells if it cannot.
        { } error => $"{error.Message} Текст на месте, послушать нельзя.",
        null => null,
    };
}

/// <param name="Open">The recording to show now.</param>
/// <param name="Same">It was made from this file before.</param>
/// <param name="Strip">Several files: what has become of them.</param>
/// <param name="Notice">A word about one file: why it was not taken, or that it is known.</param>
internal sealed record ImportOutcome(string? Open, bool Same, string? Strip, string? Notice);
