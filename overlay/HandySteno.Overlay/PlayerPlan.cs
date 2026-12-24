using System.Globalization;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Where the sound of the shown recording comes from.</summary>
internal enum SoundFrom
{
    /// <summary>Nothing can be heard: the player says why.</summary>
    None,

    /// <summary>mic.wav and system.wav of a call, read by the program itself.</summary>
    Call,

    /// <summary>An imported WAV of the same kind, read by the program itself.</summary>
    Wave,

    /// <summary>Any other file: Windows plays it.</summary>
    Windows,
}

/// <summary>What the player can do now, or why not.</summary>
internal readonly record struct PlayerChoice(SoundFrom From, string? Message)
{
    public bool Playable => From != SoundFrom.None;
}

/// <summary>What is known about the shown recording. Gathered by the window, so that the choice needs no disk.</summary>
/// <param name="Recording">A call is being recorded or is about to be: its sound would get into it.</param>
/// <param name="Folder">The folder of the recording, null with a core on another computer.</param>
/// <param name="CallSound">mic.wav or system.wav is still there.</param>
/// <param name="SoundRemoved">sound.json says the sound has gone by the time to keep it.</param>
/// <param name="Source">Why the source of a file cannot be read, as <see cref="Soundtrack.Problem"/> says.</param>
/// <param name="WindowsFailed">Windows has already refused this file.</param>
internal sealed record PlayerFacts(
    bool Recording, string? Folder, FileWork? File = null, bool CallSound = false, bool SoundRemoved = false,
    FileError? Source = null, bool WindowsFailed = false, bool Video = false);

/// <summary>Rules of the player that need no window: what can be heard, places, steps and speed.</summary>
internal static class PlayerPlan
{
    /// <summary>Arrows move by this many seconds.</summary>
    public const double Step = 5;

    public static bool NarrowReading(double width) => width < 760;

    public static bool AcceptKeys(bool modified, bool editing, bool recordVisible, bool playable) =>
        !modified && !editing && recordVisible && playable;

    /// <summary>A row is heard from a moment before its start, as the eye goes there first.</summary>
    public const double Lead = .05;

    public static readonly double[] Speeds = [1, 1.25, 1.5, 2];

    public static string Recording => Speech.Of("Во время записи звук не играет, чтобы он не попал в запись.", "The sound does not play while recording, so that it does not get into the recording.");
    public static string Elsewhere => Speech.Of("Звук этой записи хранится на другом компьютере.", "The sound of this recording is on another computer.");
    public static string Removed => Speech.Of("Звук удалён по сроку хранения. Текст и время остались.", "The sound was deleted when its time ran out. The text and the times stay.");
    public static string NoSound => Speech.Of("Звука у этой записи нет. Текст и время остались.", "This recording has no sound. The text and the times stay.");
    public static string WindowsCannot => Speech.Of("Windows не может проиграть этот файл. Текст и время остаются.", "Windows cannot play this file. The text and the times stay.");

    public static PlayerChoice Choose(PlayerFacts facts)
    {
        if (facts.Recording) return new(SoundFrom.None, Recording);
        if (facts.Folder == null) return new(SoundFrom.None, Elsewhere);
        if (facts.File is { } file)
        {
            if (facts.Source is { Code: not "format" } problem)
                return new(SoundFrom.None, FileText.Silent(file, problem) ?? problem.Message);
            if (facts.Source == null && !facts.Video) return new(SoundFrom.Wave, null);
            return facts.WindowsFailed ? new(SoundFrom.None, WindowsCannot) : new(SoundFrom.Windows, null);
        }
        if (facts.CallSound) return new(SoundFrom.Call, null);
        return new(SoundFrom.None, facts.SoundRemoved ? Removed : NoSound);
    }

    public static double NextSpeed(double speed) => Speeds[(Array.IndexOf(Speeds, speed) + 1) % Speeds.Length];

    /// <summary>1×, 1,25×: the way it is said in Russian.</summary>
    public static string SpeedText(double speed) => speed.ToString("0.##", CallsText.Local) + "×";

    public static double Clamp(double seconds, double length) =>
        Math.Clamp(double.IsFinite(seconds) ? seconds : 0, 0, Math.Max(0, length));

    public static double Nudge(double position, int steps, double length) => Clamp(position + steps * Step, length);

    /// <summary>The length shown under the player: the recording, or its words if they go further.</summary>
    public static double Length(double elapsed, double? measured, IReadOnlyList<FeedRow> feed)
    {
        var words = feed.Count == 0 ? 0 : feed.Max(row => row.End ?? row.Start);
        return Math.Max(measured is > 0 ? measured.Value : elapsed, words);
    }

    /// <summary>The row sounding at this place: the last one begun. -1 before the first.</summary>
    public static int Heard(IReadOnlyList<FeedRow> feed, double position)
    {
        var heard = -1;
        for (var i = 0; i < feed.Count; i++)
            if (feed[i].Start <= position + Lead) heard = i;
        return heard;
    }

    public static bool PlaysUnroll(IReadOnlyList<double>? loudness) => loudness is { Count: > 0 };

    internal static IReadOnlyList<FeedRow> RowsForMark(IEnumerable<FeedRow> feed, IReadOnlyList<WorkSpeakerPiece> pieces)
    {
        var starts = pieces.Select(piece => piece.StartS).ToHashSet();
        return feed.Where(row => row.Utterance >= 0 && starts.Contains(row.Start)).OrderBy(row => row.Start).ToArray();
    }

    internal static bool HasSingleSpeaker(IReadOnlyList<FeedRow> rows) =>
        rows.Count > 0 && rows.All(row => row.Part.Speaker == rows[0].Part.Speaker);

    internal static string SpeakerMenuTitle(int count)
    {
        if (count == 1) return Speech.Of("Только эта реплика", "Only this phrase");
        var noun = count % 100 is >= 11 and <= 14 ? Speech.Of("реплик", "phrases") : (count % 10) switch
        {
            1 => Speech.Of("реплика", "phrase"),
            2 or 3 or 4 => Speech.Of("реплики", "phrases"),
            _ => Speech.Of("реплик", "phrases"),
        };
        return Speech.Of($"Эти {count} {noun}", $"These {count} {noun}");
    }

    public static WorkSpeakerPiece[] GardenSpeakers(IReadOnlyList<FeedRow> feed, double length) => feed
        .Where(row => row.Utterance >= 0)
        .Select(row =>
        {
            int? speaker = row.Mine ? 0 : row.Part.Speaker;
            var sign = row.Part.Manual ? WorkSigns.Manual : speaker == null ? WorkSigns.Unknown
                : row.Part.Overlap ? WorkSigns.Overlap
                : row.Part.Certainty == "weak" ? WorkSigns.Weak : WorkSigns.Sure;
            return new WorkSpeakerPiece(row.Start, row.End ?? length, speaker, null, sign);
        })
        .Where(piece => piece.EndS >= piece.StartS)
        .ToArray();

    /// <summary>The speaker whose color the sign takes: whoever is heard now. Null for me or nobody known.</summary>
    public static int? Voice(IReadOnlyList<FeedRow> feed, double position) =>
        Heard(feed, position) is var i and >= 0 && feed[i] is var row && (row.End is not { } end || position <= end + 1)
            ? row.Mine ? 0 : row.Part.Speaker
            : null;

    /// <summary>The same answer for a feed that does not change: a picture asks it for every blade of grass.</summary>
    public static Func<double, int?> VoiceOf(IReadOnlyList<FeedRow> feed)
    {
        var order = Enumerable.Range(0, feed.Count).OrderBy(i => feed[i].Start).ToArray();
        var starts = order.Select(i => feed[i].Start).ToArray();
        // Rows may overlap and stand out of order: among those already begun the last one of the feed is heard.
        for (int i = 1; i < order.Length; i++) order[i] = Math.Max(order[i], order[i - 1]);
        return position =>
        {
            int low = 0, high = starts.Length;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (starts[middle] <= position + Lead) low = middle + 1; else high = middle;
            }
            if (low == 0) return null;
            var row = feed[order[low - 1]];
            return row.End is { } end && position > end + 1 ? null : row.Mine ? 0 : row.Part.Speaker;
        };
    }
}
