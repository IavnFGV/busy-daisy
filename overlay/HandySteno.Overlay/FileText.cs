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

    /// <summary>Most recordings taken at once: more is a mistake rather than a wish.</summary>
    private const int Most = 500;

    /// <summary>Sorts out dropped files and folders. Folders are read with everything inside them.</summary>
    public static FileChoice Choose(IReadOnlyList<string> paths, Func<string, bool> isFolder, Func<string, FolderContents> read)
    {
        if (paths.Count == 0) return new([], [], "Это не файл с диска. Сначала сохраните его на компьютер.");
        var (taken, refused, skipped, folders) = (new List<string>(), new List<string>(), 0, 0);
        foreach (var path in paths)
        {
            if (!isFolder(path))
            {
                if (Readable(path)) taken.Add(path); else refused.Add(Name(path));
                continue;
            }
            folders++;
            var inside = read(path);
            if (inside.TooMany) return new([], [], "В папке слишком много файлов. Перетащите папку поменьше или сами записи.");
            var fit = inside.Files.Where(Readable).ToList();
            taken.AddRange(fit);
            refused.AddRange(inside.Unread);
            skipped += inside.Files.Count - fit.Count;
        }
        taken = taken.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (taken.Count > Most)
            return new([], [], $"Записей слишком много: {taken.Count}. За один раз можно добавить до {Most}.");
        var folder = paths.Count == 1 && folders == 1 ? Name(paths[0]) : null;
        if (taken.Count > 0) return new(taken, refused, null, folder, skipped);
        var formats = string.Join(", ", Formats);
        return new([], refused, folders > 0
            ? refused.Count > 0 ? $"Записей не нашлось. Не удалось прочитать или не подошли: {Names(refused)}."
                : $"В папке нет записей. Подойдут {formats}."
            : paths.Count > 1 ? $"Ни один файл не подошёл. Подойдут {formats}."
            : $"Такой файл программа не читает. Подойдут {formats}.", folder, skipped);
    }

    private static string Name(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>A folder may bring dozens of names; the line stays readable.</summary>
    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= 4 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} и ещё {names.Count - 3}";

    private static bool Readable(string path) => Formats.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase);

    /// <summary>What to do after the core has taken files: open one, tell in a strip, or say why nothing came of it.</summary>
    public static ImportOutcome Outcome(IReadOnlyList<ImportedFile> files, IReadOnlyList<string> refused, int skipped = 0)
    {
        var made = files.Where(file => file.Call != null).ToList();
        var same = files.Where(file => file.Call == null && file.Same != null).ToList();
        // Nothing is wrong with these: the user only has to download them.
        var away = files.Where(file => file.Error?.Code == "offline").Select(file => Path.GetFileName(file.Path)).ToList();
        var bad = files.Where(file => file.Call == null && file.Same == null && file.Error?.Code != "offline")
            .Select(file => Path.GetFileName(file.Path)).Concat(refused).ToList();
        if (files.Count + refused.Count == 1 && skipped == 0)
            return files is [{ } one] && (one.Call ?? one.Same) is { } call
                ? new(call, one.Same != null, null, one.Same != null ? "Этот файл уже открывали" : null)
                : new(null, false, null, files is [{ Error.Message: { } message }] ? message : "Файл не подошёл.");
        var cloud = $"Только в облаке, сначала скачайте: {Names(away)}";
        if (made.Count + same.Count == 0)
            return new(null, false, null, string.Join(" ", new[]
            {
                bad.Count > 0 ? $"Ни один файл не подошёл: {Names(bad)}." : "",
                away.Count > 0 ? cloud + "." : "",
            }.Where(text => text != "")));
        var said = new List<string>();
        if (made.Count > 0)
            said.Add($"Добавлено: {made.Count} {MinutesText.Plural(made.Count, "файл", "файла", "файлов")}. Распознаем по очереди");
        if (same.Count > 0) said.Add($"Уже открывали: {Names(same.Select(file => Path.GetFileName(file.Path)).ToList())}");
        if (away.Count > 0) said.Add(cloud);
        if (bad.Count > 0) said.Add($"{(bad.Count == 1 ? "Не подошёл" : "Не подошли")}: {Names(bad)}");
        if (skipped > 0) said.Add($"Не аудио и не видео: {skipped} {MinutesText.Plural(skipped, "файл", "файла", "файлов")}");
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
            "running" when work.Stage == "gaps" => "Слушаем непонятные места ещё раз",
            "running" when work.Stage == "again" => "Распознаём текст заново",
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
        { Stage: "gaps" } => "Слушаем непонятные места ещё раз",
        { Stage: "again" } => "Распознаём текст заново",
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

    /// <summary>Time left in words. Null means it is still being estimated.</summary>
    public static string Left(double? seconds) => seconds switch
    {
        null => "считаем…",
        < 60 => "меньше минуты",
        _ => $"примерно {Math.Round(seconds.Value / 60, MidpointRounding.AwayFromZero)} мин",
    };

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
