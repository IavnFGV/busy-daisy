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

    public static string Filter => Speech.Text("file.audio-and-video", string.Join(";", Formats.Select(format => "*." + format.ToLowerInvariant())));

    /// <summary>Most recordings taken at once: more is a mistake rather than a wish.</summary>
    private const int Most = 500;

    /// <summary>Sorts out dropped files and folders. Folders are read with everything inside them.</summary>
    public static FileChoice Choose(IReadOnlyList<string> paths, Func<string, bool> isFolder, Func<string, FolderContents> read)
    {
        if (paths.Count == 0) return new([], [], Speech.Text("file.this-is-not-a-file"));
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
            if (inside.TooMany) return new([], [], Speech.Text("file.there-are-too-many-files"));
            var fit = inside.Files.Where(Readable).ToList();
            taken.AddRange(fit);
            refused.AddRange(inside.Unread);
            skipped += inside.Files.Count - fit.Count;
        }
        taken = taken.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (taken.Count > Most)
            return new([], [], Speech.Text("file.too-many-recordings-you-can", taken.Count, Most));
        var folder = paths.Count == 1 && folders == 1 ? Name(paths[0]) : null;
        if (taken.Count > 0) return new(taken, refused, null, folder, skipped);
        var formats = string.Join(", ", Formats);
        return new([], refused, folders > 0
            ? refused.Count > 0 ? Speech.Text("file.no-recordings-found-could-not", Names(refused))
                : Speech.Text("file.there-are-no-recordings", formats)
            : paths.Count > 1 ? Speech.Text("file.none-of-the-files-fits", formats)
            : Speech.Text("file.the-program-does-not-read", formats), folder, skipped);
    }

    private static string Name(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));

    /// <summary>A folder may bring dozens of names; the line stays readable.</summary>
    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= 4 ? string.Join(", ", names) : Speech.Text("file.and-more", string.Join(", ", names.Take(3)), names.Count - 3);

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
                ? new(call, one.Same != null, null, one.Same != null ? Speech.Text("file.this-file-was-opened-before") : null)
                : new(null, false, null, files is [{ Error.Message: { } message }] ? message : Speech.Text("file.the-file-does-not-fit"));
        var cloud = Speech.Text("file.only-in-the-cloud-download", Names(away));
        if (made.Count + same.Count == 0)
            return new(null, false, null, string.Join(" ", new[]
            {
                bad.Count > 0 ? Speech.Text("file.none-of-the-files-fits-named", Names(bad)) : "",
                away.Count > 0 ? cloud + "." : "",
            }.Where(text => text != "")));
        var said = new List<string>();
        if (made.Count > 0)
            said.Add(Speech.Many("file.added", made.Count));
        if (same.Count > 0) said.Add(Speech.Text("file.opened-before", Names(same.Select(file => Path.GetFileName(file.Path)).ToList())));
        if (away.Count > 0) said.Add(cloud);
        if (bad.Count > 0) said.Add(Speech.Text(bad.Count == 1 ? "file.one-did-not-fit" : "file.did-not-fit", Names(bad)));
        if (skipped > 0) said.Add(Speech.Many("file.skipped", skipped));
        return new(null, false, string.Join(". ", said), null);
    }

    public static string Status(FileWork work)
    {
        var ready = work.DurationS is { } whole
            ? Speech.Text("common.of", MinutesText.Time(Math.Min(work.ProcessedS, whole)), MinutesText.Time(whole)) : MinutesText.Time(work.ProcessedS);
        var text = work.Stage == "speakers" ? Speech.Text("file.the-text-is-ready") : work.ProcessedS > 0 ? Speech.Text("common.transcribed", ready) : "";
        // Without its source the rest cannot be transcribed.
        var lost = work.Source?.Error is { } error && error.Message != work.Error?.Message ? " " + error.Message : "";
        return work.State switch
        {
            "waiting" => Speech.Text("file.waits-for-the-call") + (text == "" ? "" : $" {text}."),
            "running" when work.Stage == "loading" => Speech.Text("common.loading-the-models"),
            "running" when work.Stage == "speakers" => Speech.Text("file.the-text-is-ready-telling"),
            "running" when work.Stage == "gaps" => Speech.Text("common.listening-to-the-unclear-places"),
            "running" when work.Stage == "again" => Speech.Text("common.transcribing-again"),
            "running" => text == "" ? Speech.Text("file.getting-ready-to-transcribe") : text,
            "paused" when work.Stage == "speakers" => Speech.Text("file.stopped-the-text-is-ready") + lost,
            "paused" => (text == "" ? Speech.Text("file.stopped") : Speech.Text("file.stopped-named", text)) + lost,
            "failed" => (work.Error?.Message ?? Speech.Text("file.could-not-transcribe-the-file")) + (text == "" ? "" : $" {text}.") + lost,
            _ => work.Error == null ? Speech.Text("file.the-transcript-is-ready") : Speech.Text("file.the-text-is-ready-but"),
        };
    }

    /// <summary>The heading under the big sign while a file is opened.</summary>
    /// <param name="call">A call is being recorded: files wait for its end.</param>
    public static string Stage(FileWork work, bool call) => work switch
    {
        { State: "failed" } => Speech.Text("common.not-transcribed"),
        { State: "paused" } => Speech.Text("common.stopped"),
        { State: "waiting" } => call ? Speech.Text("common.waits-for-the-call") : Speech.Text("common.waits-in-the-queue"),
        { State: "done" } => Speech.Text("common.done"),
        { Stage: "loading" } => Speech.Text("common.loading-the-models"),
        { Stage: "speakers" } => Speech.Text("common.working-out-who-speaks"),
        { Stage: "gaps" } => Speech.Text("common.listening-to-the-unclear-places"),
        { Stage: "again" } => Speech.Text("common.transcribing-again"),
        { ProcessedS: <= 0 } => Speech.Text("file.reading-the-file"),
        _ => Speech.Text("file.transcribing"),
    };

    /// <summary>The line under the heading. No time to the end: the core does not know it.</summary>
    public static string Detail(FileWork work, bool call)
    {
        var lost = work.Source?.Error is { } error && error.Message != work.Error?.Message ? " " + error.Message : "";
        var ready = work.DurationS is { } whole
            ? Speech.Text("common.transcribed-of", MinutesText.Time(Math.Min(work.ProcessedS, whole)), MinutesText.Time(whole))
            : Speech.Text("common.transcribed", MinutesText.Time(work.ProcessedS));
        return work switch
        {
            { State: "failed" } => (work.Error?.Message ?? Speech.Text("file.could-not-transcribe-the-file")) + lost,
            { State: "paused" } => Speech.Text("file.what-is-ready-is-saved") + lost,
            { State: "waiting" } => call ? Speech.Text("file.it-will-start-after") : Speech.Text("file.it-will-start-as-soon"),
            { State: "done" } => "",
            { Stage: "speakers" } => Speech.Text("file.the-text-is-ready-to-read"),
            { Stage: "speech", ProcessedS: > 0 } => ready,
            _ => "",
        };
    }

    /// <summary>Time left in words. Null means it is still being estimated.</summary>
    public static string Left(double? seconds) => seconds switch
    {
        null => Speech.Text("file.estimating"),
        < 60 => Speech.Text("file.less-than-a-minute"),
        _ => Speech.Text("file.about-min", Math.Round(seconds.Value / 60, MidpointRounding.AwayFromZero)),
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
        FileAction.Stop => Speech.Text("common.stop"), FileAction.Continue => Speech.Text("common.resume"), FileAction.Find => Speech.Text("common.locate-the-file"), _ => "",
    };


    /// <summary>Why a finished recording cannot be heard here. Null when it can.</summary>
    public static string? Silent(FileWork work, FileError? playback) => (SourceError(work) ?? playback) switch
    {
        { Code: "offline" } => Speech.Text("file.the-original-file-is-only"),
        { Code: "missing" } => Speech.Text("file.the-original-file-was-moved"),
        { Code: "different_file" } => Speech.Text("file.the-original-file-has-changed"),
        { Code: "format" } => null, // Windows plays such files: the player tells if it cannot.
        { } error => Speech.Text("file.the-text-is-here-but", error.Message),
        null => null,
    };
}

/// <param name="Open">The recording to show now.</param>
/// <param name="Same">It was made from this file before.</param>
/// <param name="Strip">Several files: what has become of them.</param>
/// <param name="Notice">A word about one file: why it was not taken, or that it is known.</param>
internal sealed record ImportOutcome(string? Open, bool Same, string? Strip, string? Notice);
