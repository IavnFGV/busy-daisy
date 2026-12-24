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

    public static string Filter => Speech.Of($"Аудио и видео|{string.Join(";", Formats.Select(format => "*." + format.ToLowerInvariant()))}", $"Audio and video|{string.Join(";", Formats.Select(format => "*." + format.ToLowerInvariant()))}");

    /// <summary>Most recordings taken at once: more is a mistake rather than a wish.</summary>
    private const int Most = 500;

    /// <summary>Sorts out dropped files and folders. Folders are read with everything inside them.</summary>
    public static FileChoice Choose(IReadOnlyList<string> paths, Func<string, bool> isFolder, Func<string, FolderContents> read)
    {
        if (paths.Count == 0) return new([], [], Speech.Of("Это не файл с диска. Сначала сохраните его на компьютер.", "This is not a file on a disk. Save it to the computer first."));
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
            if (inside.TooMany) return new([], [], Speech.Of("В папке слишком много файлов. Перетащите папку поменьше или сами записи.", "There are too many files in the folder. Drag a smaller folder or the recordings themselves."));
            var fit = inside.Files.Where(Readable).ToList();
            taken.AddRange(fit);
            refused.AddRange(inside.Unread);
            skipped += inside.Files.Count - fit.Count;
        }
        taken = taken.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (taken.Count > Most)
            return new([], [], Speech.Of($"Записей слишком много: {taken.Count}. За один раз можно добавить до {Most}.", $"Too many recordings: {taken.Count}. You can add up to {Most} at a time."));
        var folder = paths.Count == 1 && folders == 1 ? Name(paths[0]) : null;
        if (taken.Count > 0) return new(taken, refused, null, folder, skipped);
        var formats = string.Join(", ", Formats);
        return new([], refused, folders > 0
            ? refused.Count > 0 ? Speech.Of($"Записей не нашлось. Не удалось прочитать или не подошли: {Names(refused)}.", $"No recordings found. Could not be read or did not fit: {Names(refused)}.")
                : Speech.Of($"В папке нет записей. Подойдут {formats}.", $"There are no recordings in the folder. These will do: {formats}.")
            : paths.Count > 1 ? Speech.Of($"Ни один файл не подошёл. Подойдут {formats}.", $"None of the files fits. These will do: {formats}.")
            : Speech.Of($"Такой файл программа не читает. Подойдут {formats}.", $"The program does not read this file. These will do: {formats}."), folder, skipped);
    }

    private static string Name(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>A folder may bring dozens of names; the line stays readable.</summary>
    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= 4 ? string.Join(", ", names) : Speech.Of($"{string.Join(", ", names.Take(3))} и ещё {names.Count - 3}", $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more");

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
                ? new(call, one.Same != null, null, one.Same != null ? Speech.Of("Этот файл уже открывали", "This file was opened before") : null)
                : new(null, false, null, files is [{ Error.Message: { } message }] ? message : Speech.Of("Файл не подошёл.", "The file does not fit."));
        var cloud = Speech.Of($"Только в облаке, сначала скачайте: {Names(away)}", $"Only in the cloud, download first: {Names(away)}");
        if (made.Count + same.Count == 0)
            return new(null, false, null, string.Join(" ", new[]
            {
                bad.Count > 0 ? Speech.Of($"Ни один файл не подошёл: {Names(bad)}.", $"None of the files fits: {Names(bad)}.") : "",
                away.Count > 0 ? cloud + "." : "",
            }.Where(text => text != "")));
        var said = new List<string>();
        if (made.Count > 0)
            said.Add(Speech.Of($"Добавлено: {made.Count} {MinutesText.Plural(made.Count, "файл", "файла", "файлов")}. Распознаем по очереди", $"Added: {made.Count} {(made.Count == 1 ? "file" : "files")}. They are transcribed one by one"));
        if (same.Count > 0) said.Add(Speech.Of($"Уже открывали: {Names(same.Select(file => Path.GetFileName(file.Path)).ToList())}", $"Opened before: {Names(same.Select(file => Path.GetFileName(file.Path)).ToList())}"));
        if (away.Count > 0) said.Add(cloud);
        if (bad.Count > 0) said.Add(Speech.Of($"{(bad.Count == 1 ? "Не подошёл" : "Не подошли")}: {Names(bad)}", $"Did not fit: {Names(bad)}"));
        if (skipped > 0) said.Add(Speech.Of($"Не аудио и не видео: {skipped} {MinutesText.Plural(skipped, "файл", "файла", "файлов")}", $"Neither audio nor video: {skipped} {(skipped == 1 ? "file" : "files")}"));
        return new(null, false, string.Join(". ", said), null);
    }

    public static string Status(FileWork work)
    {
        var ready = work.DurationS is { } whole
            ? Speech.Of($"{MinutesText.Time(Math.Min(work.ProcessedS, whole))} из {MinutesText.Time(whole)}", $"{MinutesText.Time(Math.Min(work.ProcessedS, whole))} of {MinutesText.Time(whole)}") : MinutesText.Time(work.ProcessedS);
        var text = work.Stage == "speakers" ? Speech.Of("Текст готов", "The text is ready") : work.ProcessedS > 0 ? Speech.Of($"Распознано {ready}", $"Transcribed {ready}") : "";
        // Without its source the rest cannot be transcribed.
        var lost = work.Source?.Error is { } error && error.Message != work.Error?.Message ? " " + error.Message : "";
        return work.State switch
        {
            "waiting" => Speech.Of("Ждёт конца звонка.", "Waits for the call to end.") + (text == "" ? "" : $" {text}."),
            "running" when work.Stage == "loading" => Speech.Of("Загружаем модели", "Loading the models"),
            "running" when work.Stage == "speakers" => Speech.Of("Текст готов, различаем собеседников", "The text is ready, telling the speakers apart"),
            "running" when work.Stage == "gaps" => Speech.Of("Слушаем непонятные места ещё раз", "Listening to the unclear places again"),
            "running" when work.Stage == "again" => Speech.Of("Распознаём текст заново", "Transcribing again"),
            "running" => text == "" ? Speech.Of("Готовимся распознавать", "Getting ready to transcribe") : text,
            "paused" when work.Stage == "speakers" => Speech.Of("Остановлено. Текст готов, собеседники ещё не различены.", "Stopped. The text is ready, the speakers are not told apart yet.") + lost,
            "paused" => (text == "" ? Speech.Of("Остановлено.", "Stopped.") : Speech.Of($"Остановлено. {text}.", $"Stopped. {text}.")) + lost,
            "failed" => (work.Error?.Message ?? Speech.Of("Не удалось распознать файл.", "Could not transcribe the file.")) + (text == "" ? "" : $" {text}.") + lost,
            _ => work.Error == null ? Speech.Of("Расшифровка готова", "The transcript is ready") : Speech.Of("Текст готов, но собеседников различить не удалось", "The text is ready, but the speakers could not be told apart"),
        };
    }

    /// <summary>The heading under the big sign while a file is opened.</summary>
    /// <param name="call">A call is being recorded: files wait for its end.</param>
    public static string Stage(FileWork work, bool call) => work switch
    {
        { State: "failed" } => Speech.Of("Не распозналось", "Not transcribed"),
        { State: "paused" } => Speech.Of("Остановлено", "Stopped"),
        { State: "waiting" } => call ? Speech.Of("Ждёт конца звонка", "Waits for the call to end") : Speech.Of("Ждёт очереди", "Waits in the queue"),
        { State: "done" } => Speech.Of("Готово", "Done"),
        { Stage: "loading" } => Speech.Of("Загружаем модели", "Loading the models"),
        { Stage: "speakers" } => Speech.Of("Разбираемся, кто говорит", "Working out who speaks"),
        { Stage: "gaps" } => Speech.Of("Слушаем непонятные места ещё раз", "Listening to the unclear places again"),
        { Stage: "again" } => Speech.Of("Распознаём текст заново", "Transcribing again"),
        { ProcessedS: <= 0 } => Speech.Of("Читаем файл", "Reading the file"),
        _ => Speech.Of("Распознаём речь", "Transcribing"),
    };

    /// <summary>The line under the heading. No time to the end: the core does not know it.</summary>
    public static string Detail(FileWork work, bool call)
    {
        var lost = work.Source?.Error is { } error && error.Message != work.Error?.Message ? " " + error.Message : "";
        var ready = work.DurationS is { } whole
            ? Speech.Of($"Распознано {MinutesText.Time(Math.Min(work.ProcessedS, whole))} из {MinutesText.Time(whole)}", $"Transcribed {MinutesText.Time(Math.Min(work.ProcessedS, whole))} of {MinutesText.Time(whole)}")
            : Speech.Of($"Распознано {MinutesText.Time(work.ProcessedS)}", $"Transcribed {MinutesText.Time(work.ProcessedS)}");
        return work switch
        {
            { State: "failed" } => (work.Error?.Message ?? Speech.Of("Не удалось распознать файл.", "Could not transcribe the file.")) + lost,
            { State: "paused" } => Speech.Of("Готовое сохранено, можно продолжить с этого места.", "What is ready is saved, you can go on from this place.") + lost,
            { State: "waiting" } => call ? Speech.Of("Начнём после звонка.", "It will start after the call.") : Speech.Of("Начнём, как только закончим предыдущий файл.", "It will start as soon as the previous file is done."),
            { State: "done" } => "",
            { Stage: "speakers" } => Speech.Of("Текст готов, его можно читать. Голоса разбираются вторым проходом.", "The text is ready to read. The voices are sorted out in a second pass."),
            { Stage: "speech", ProcessedS: > 0 } => ready,
            _ => "",
        };
    }

    /// <summary>Time left in words. Null means it is still being estimated.</summary>
    public static string Left(double? seconds) => seconds switch
    {
        null => Speech.Of("считаем…", "estimating…"),
        < 60 => Speech.Of("меньше минуты", "less than a minute"),
        _ => Speech.Of($"примерно {Math.Round(seconds.Value / 60, MidpointRounding.AwayFromZero)} мин", $"about {Math.Round(seconds.Value / 60, MidpointRounding.AwayFromZero)} min"),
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
        FileAction.Stop => Speech.Of("Остановить", "Stop"), FileAction.Continue => Speech.Of("Продолжить", "Resume"), FileAction.Find => Speech.Of("Указать файл", "Locate the file"), _ => "",
    };


    /// <summary>Why a finished recording cannot be heard here. Null when it can.</summary>
    public static string? Silent(FileWork work, FileError? playback) => (SourceError(work) ?? playback) switch
    {
        { Code: "offline" } => Speech.Of("Исходный файл хранится только в облаке. Текст на месте, а послушать можно будет, когда файл скачается.", "The original file is only in the cloud. The text is here, and you can listen once the file is downloaded."),
        { Code: "missing" } => Speech.Of("Исходный файл переехал или удалён. Текст на месте, послушать нельзя.", "The original file was moved or deleted. The text is here, but there is nothing to listen to."),
        { Code: "different_file" } => Speech.Of("Исходный файл с тех пор изменился. Текст на месте, послушать нельзя.", "The original file has changed since then. The text is here, but there is nothing to listen to."),
        { Code: "format" } => null, // Windows plays such files: the player tells if it cannot.
        { } error => Speech.Of($"{error.Message} Текст на месте, послушать нельзя.", $"{error.Message} The text is here, but there is nothing to listen to."),
        null => null,
    };
}

/// <param name="Open">The recording to show now.</param>
/// <param name="Same">It was made from this file before.</param>
/// <param name="Strip">Several files: what has become of them.</param>
/// <param name="Notice">A word about one file: why it was not taken, or that it is known.</param>
internal sealed record ImportOutcome(string? Open, bool Same, string? Strip, string? Notice);
