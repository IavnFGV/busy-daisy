using System.Globalization;
using System.IO;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Which recordings the list shows.</summary>
internal enum ShelfFilter { All, Calls, Video, Sound, Projects, Working }

/// <summary>Recordings of one day or one stretch of time, newest first.</summary>
internal sealed record ShelfDay(string Name, IReadOnlyList<SavedCall> Calls);

/// <summary>
/// The list of recordings without the window: filters, days, words and signs, as in design/recording-window.html (?view=list).
/// </summary>
internal static class Shelf
{
    private static readonly CultureInfo Local = CallsText.Local;

    public static bool Fits(SavedCall call, ShelfFilter filter) => filter switch
    {
        ShelfFilter.Calls => call.Call,
        ShelfFilter.Video => call.Sort == Kinds.Video,
        ShelfFilter.Sound => call.Sort == Kinds.Audio,
        ShelfFilter.Projects => call.Sort == Kinds.Project,
        _ => true,
    };

    /// <summary>The file is being recognised, waits for it or has been stopped on the way.</summary>
    public static bool InWork(FileWork? work) => work is { State: "waiting" or "running" or "paused" };

    /// <summary>Place among the waiting files, from 1, in the order the core keeps them. Null for a file that does not wait.</summary>
    public static int? QueuePlace(IReadOnlyList<FileWork> jobs, string call)
    {
        var place = 0;
        foreach (var job in jobs.Where(job => job.State == "waiting"))
        {
            place++;
            if (job.Call == call) return place;
        }
        return null;
    }

    /// <summary>The work in the order of the queue, without days: what goes, what waits by its place, what has been stopped.</summary>
    public static ShelfDay Queue(IEnumerable<SavedCall> calls, Func<SavedCall, FileWork?> work, IReadOnlyList<FileWork> jobs) =>
        new("", calls.SelectMany(call => call.Sort == Kinds.Project ? (call.Items ?? []).Select(item => item with { Project = call.Id }) : new[] { call })
            .Select(call => (Call: call, Work: work(call)))
            .Where(item => InWork(item.Work))
            .OrderBy(item => item.Work!.State switch { "running" => 0, "waiting" => 1, _ => 2 })
            .ThenBy(item => QueuePlace(jobs, item.Call.Id) ?? int.MaxValue)
            .ThenByDescending(item => item.Call.Started)
            .Select(item => item.Call).ToList());

    /// <summary>Newest first, in days as the mock-up groups them.</summary>
    public static IReadOnlyList<ShelfDay> Group(IEnumerable<SavedCall> calls, ShelfFilter filter, DateTime now)
    {
        var days = new List<ShelfDay>();
        foreach (var call in calls.SelectMany(call => filter is ShelfFilter.All or ShelfFilter.Projects || call.Items == null
                         ? new[] { call } : call.Items.Select(item => item with { Project = call.Id })).Where(call => Fits(call, filter))
                     .OrderByDescending(call => call.Started).ThenByDescending(call => call.Id, StringComparer.Ordinal))
        {
            var name = Day(call.Started, now);
            if (days.Count > 0 && days[^1].Name == name) ((List<SavedCall>)days[^1].Calls).Add(call);
            else days.Add(new(name, new List<SavedCall> { call }));
        }
        return days;
    }

    public static string Day(DateTime started, DateTime now)
    {
        var days = (now.Date - started.Date).Days;
        if (days <= 0) return Speech.Of("Сегодня", "Today");
        if (days == 1) return Speech.Of("Вчера", "Yesterday");
        var monday = now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7));
        if (started.Date >= monday) return Speech.Of("На этой неделе", "This week");
        if (started.Date >= monday.AddDays(-7)) return Speech.Of("На прошлой неделе", "Last week");
        var month = Local.DateTimeFormat.MonthNames[started.Month - 1];
        month = char.ToUpper(month[0], Local) + month[1..];
        return started.Year == now.Year ? month : $"{month} {started.Year}";
    }

    /// <summary>A file is known by its name, a call of this program by its topic.</summary>
    public static string Title(SavedCall call) =>
        call.Title is { Length: > 0 } title ? title
        : call.Imported ? Path.GetFileNameWithoutExtension(call.File?.Source?.Name) is { Length: > 0 } name ? name : Speech.Of("Запись из файла", "Recording from a file")
        : call.Topic is { Length: > 0 } topic ? topic : Speech.Of("Звонок", "Call");

    public static string KindWord(SavedCall call) => call.Marked ? Speech.Of("звонок", "call") : call.Sort switch
    {
        Kinds.Video => Speech.Of("видео", "video"),
        Kinds.Audio => Speech.Of("звук", "audio"),
        Kinds.Project => Speech.Of("Проект", "Project"),
        _ => Speech.Of("звонок", "call"),
    };

    /// <summary>"14:20, видео, 48 минут". The day is said by the heading, older ones also name their date.</summary>
    public static string Meta(SavedCall call, FileWork? work, DateTime now)
    {
        if (call.Sort == Kinds.Project) return Speech.Of($"Проект, {call.Items?.Count ?? 0} {MinutesText.Plural(call.Items?.Count ?? 0, "запись", "записи", "записей")}, {Length(call.LengthS)}", $"Project, {call.Items?.Count ?? 0} {(call.Items?.Count == 1 ? "recording" : "recordings")}, {Length(call.LengthS)}");
        var monday = now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7));
        var recent = call.Started.Date >= monday.AddDays(-7);
        var when = call.Started.ToString(recent ? "H:mm" : "d MMMM, H:mm", Local);
        if (recent && (now.Date - call.Started.Date).Days is >= 2 and < 14)
            when = call.Started.ToString("dddd", Local) + ", " + when;
        var length = Length(call.LengthS > 0 ? call.LengthS : (int)Math.Round(work?.DurationS ?? 0));
        return string.Join(", ", new[] { when, KindWord(call), length }.Where(part => part != ""));
    }

    /// <summary>The length said in words: "1 минута 34 секунды", "33 минуты", "1 ч 6 мин". Empty when unknown.</summary>
    public static string Length(int seconds)
    {
        if (seconds <= 0) return "";
        if (seconds < 60) return Speech.Of($"{seconds} {MinutesText.Plural(seconds, "секунда", "секунды", "секунд")}", $"{seconds} {(seconds == 1 ? "second" : "seconds")}");
        if (seconds < 120)
        {
            var rest = seconds - 60;
            return Speech.Of("1 минута", "1 minute") + (rest == 0 ? "" : Speech.Of($" {rest} {MinutesText.Plural(rest, "секунда", "секунды", "секунд")}", $" {rest} {(rest == 1 ? "second" : "seconds")}"));
        }
        if (seconds < 3600 - 30)
        {
            var minutes = (int)Math.Round(seconds / 60.0);
            return Speech.Of($"{minutes} {MinutesText.Plural(minutes, "минута", "минуты", "минут")}", $"{minutes} {(minutes == 1 ? "minute" : "minutes")}");
        }
        var all = (int)Math.Round(seconds / 60.0);
        return all % 60 == 0 ? Speech.Of($"{all / 60} ч", $"{all / 60} h") : Speech.Of($"{all / 60} ч {all % 60} мин", $"{all / 60} h {all % 60} min");
    }

    /// <summary>Percent of the work, from 0 to 100, or null when it cannot be measured honestly.</summary>
    public static int? Percent(FileWork work) =>
        work.State is "done" || work.Stage is not ("speech" or "speakers") ? null
        : work.Stage == "speakers" && work.State != "running" ? null // The voices will start over.
        : work.Progress is { } given ? (int)Math.Floor(Math.Clamp(given, 0, 100))
        : FileText.Share(work) is { } share ? (int)Math.Floor(share * 100) : null;

    /// <summary>How much of the sign is lit. The voices are a second pass and fill it again; a stopped one has its text ready.</summary>
    public static double Filled(FileWork work) =>
        work is { Stage: "speakers", State: not ("running" or "failed") } ? .97 : Percent(work) / 100.0 ?? 0;

    /// <summary>What happens to the recording now. Empty when it is simply ready.</summary>
    /// <param name="call">A call is being recorded: files wait for its end.</param>
    public static string State(FileWork? work, bool call = false, int? place = null) => work switch
    {
        null => "",
        { State: "waiting" } => call ? Speech.Of("Ждёт конца звонка", "Waits for the call to end") : place is { } n ? Speech.Of($"В очереди: {n}-й", $"In the queue: {n}") : Speech.Of("Ждёт очереди", "Waits in the queue"),
        { State: "running", Stage: "loading" } => Speech.Of("Загружаем модели", "Loading the models"),
        { State: "running", Stage: "gaps" } => Speech.Of("Слушаем непонятные места ещё раз", "Listening to the unclear places again"),
        { State: "running", Stage: "again" } => Speech.Of("Распознаём текст заново", "Transcribing again"),
        { State: "running", Stage: "speakers" } => Speech.Of("Разбираемся, кто говорит", "Working out who speaks") + (Percent(work) is { } voices ? $", {voices}%" : ""),
        { State: "running" } => Percent(work) is { } percent ? Speech.Of($"Распознаётся, {percent}%", $"Transcribing, {percent}%")
            : work.ProcessedS > 0 ? Speech.Of($"Распознано {MinutesText.Time(work.ProcessedS)}", $"Transcribed {MinutesText.Time(work.ProcessedS)}") : Speech.Of("Распознаётся", "Transcribing"),
        { State: "paused" } => Percent(work) is { } stopped ? Speech.Of($"Остановлено на {stopped}%", $"Stopped at {stopped}%") : Speech.Of("Остановлено", "Stopped"),
        { State: "failed" } => Speech.Of("Не распозналось", "Not transcribed"),
        { Error.Code: "speakers" } => Speech.Of("Не удалось понять, кто говорит", "Could not work out who speaks"),
        { Source.Error.Code: "missing" } => Speech.Of("Исходный файл переехал", "The original file was moved"),
        { Source.Error.Code: "offline" } => Speech.Of("Исходный файл в облаке", "The original file is in the cloud"),
        { Source.Error.Code: "different_file" } => Speech.Of("Исходный файл изменился", "The original file has changed"),
        _ => "",
    };

    /// <summary>The row's state: the work's words, else the no-speech words of a ready call.</summary>
    /// <param name="call">The row's call.</param>
    /// <param name="work">The work of the file, if any.</param>
    /// <param name="busy">A call is being recorded: files wait for its end.</param>
    /// <param name="place">The queue place of the file, for a waiting one.</param>
    public static string State(SavedCall call, FileWork? work = null, bool busy = false, int? place = null)
    {
        var text = State(work, busy, place);
        if (text != "" || call.Sort == Kinds.Project || call.Missing || call.Error is not null) return text;
        // A ready call without speech says so in its row.
        return call.NoSpeech is { } reason ? NoSpeech.Row(reason) ?? text : text;
    }

    /// <summary>What has been made from the recording.</summary>
    public static string Has(SavedCall call)
    {
        if (call.Sort != Kinds.Project) return call.Minutes ? Speech.Of("Протокол", "Minutes") : "";
        var items = call.Items ?? [];
        var ready = items.Count(item => !item.Missing && item.Error == null && (item.File == null || item.File.State == "done"));
        return ready == items.Count ? "" : Speech.Of($"Распознано {ready} из {items.Count}", $"Transcribed {ready} of {items.Count}");
    }

    public static RaySignForm Form(SavedCall call) => call.Call ? RaySignForm.Phone
        : call.Sort == Kinds.Video ? RaySignForm.Camera : RaySignForm.Speaker;

    /// <summary>
    /// The ring of a row: 48 rays fill up while the file is recognised; a ready one has 24 rays in the colors of who spoke.
    /// Without shares from the core it is one color.
    /// </summary>
    public static RaySignState Sign(SavedCall call, FileWork? work)
    {
        if (call.Sort == Kinds.Project) return new() { Speakers = Speakers(call.Parts),
            Seams = call.Items is { Count: > 1 and <= 6 } items && call.LengthS > 0
                ? items.Skip(1).Select(item => item.StartS / (call.DurationS ?? call.LengthS)).ToArray() : null };
        if (work is { State: not "done" })
            return new()
            {
                Count = 48,
                Progress = Filled(work),
                Working = work.State == "running",
                Failed = work.State == "failed",
            };
        return new() { Speakers = Speakers(call.Parts) };
    }

    public static IReadOnlyList<RaySpeakerPart> Speakers(IReadOnlyList<SpeakerShare>? parts)
    {
        var known = parts?.Where(part => part.Share > 0 && double.IsFinite(part.Share)).ToList();
        if (known is not { Count: > 0 }) return [new(0, 1)]; // One color: the accent.
        var whole = known.Sum(part => part.Share);
        return known.Select(part => new RaySpeakerPart(part.Speaker, part.Share / whole)).ToArray();
    }

    /// <summary>
    /// The picture for the list: the cover, else the first frame. Null when there is none, the files are only in the cloud
    /// or the name would lead out of the folder of the recording.
    /// </summary>
    public static string? Cover(string? recordings, SavedCall call)
    {
        if (recordings == null || call.Away || call.Frames is not { Count: > 0 } frames) return null;
        var frame = frames.FirstOrDefault(item => item.Cover) ?? frames[0];
        return Inside(Path.Combine(recordings, call.Id), frame.File);
    }

    /// <summary>A name relative to the folder, or null when it is not one.</summary>
    public static string? Inside(string folder, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) || name.Contains(':')) return null;
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, name));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
