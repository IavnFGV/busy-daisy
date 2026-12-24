using System.Globalization;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about saved calls.</summary>
internal static class CallsText
{
    internal static CultureInfo Local => CultureInfo.GetCultureInfo(Speech.Russian ? "ru-RU" : "en-GB");

    internal static string Quoted(string name) => Speech.Text("calls.value", name);

    /// <summary>For the middle of a phrase. Only the first letter: English months keep theirs.</summary>
    internal static string Lower(string text) => text.Length == 0 ? text : char.ToLower(text[0], Local) + text[1..];

    public static string Title(DateTime started, DateTime now) => (now.Date - started.Date).Days switch
    {
        0 => Speech.Text("calls.today", $"{started:H:mm}"),
        1 => Speech.Text("calls.yesterday", $"{started:H:mm}"),
        _ => started.ToString(started.Year == now.Year ? "d MMMM, H:mm" : "d MMMM yyyy, H:mm", Local),
    };

    public static string Length(int seconds) => seconds switch
    {
        < 60 => Speech.Text("common.s", seconds),
        < 3600 => Speech.Text("calls.min", seconds / 60),
        _ => Speech.Text("common.h-min", seconds / 3600, $"{seconds % 3600 / 60:00}"),
    };

    /// <summary>A recording from a file is known by the name of the file, a call by its day.</summary>
    public static string Name(SavedCall call, DateTime now) => call.File?.Source?.Name ?? Title(call.Started, now);

    public static string Facts(SavedCall call, bool shown, DateTime now)
    {
        var facts = new List<string>();
        if (call.Imported) facts.AddRange([Speech.Text("calls.from-a-file"), Lower(Title(call.Started, now))]);
        if (!call.Imported || call.LengthS > 0) facts.Add(Length(call.LengthS));
        if (call.Sound > 0) facts.Add(Size(call.Bytes));
        if (call.Minutes) facts.Add(Speech.Text("calls.has-minutes"));
        if (call.Sound == 0 && !call.Imported) facts.Add(Speech.Text("calls.the-sound-is-gone"));
        if (call.Away) facts.Add(call.Imported ? Speech.Text("calls.part-of-the-data") : Speech.Text("calls.files-are-in-onedrive"));
        if (shown) facts.Add(Speech.Text("calls.open-now"));
        return string.Join(", ", facts);
    }

    /// <summary>What goes with a call that is thrown away.</summary>
    public static string Deleting(SavedCall call) => (call.Imported ? Speech.Text("calls.the-text-and-the-minutes") : Speech.Text("calls.the-sound-the-text")) +
        Speech.Text("calls.will-go-to-the-windows") +
        (call.Imported ? Speech.Text("calls.the-original-file-will-stay") : "");

    public static string Days(int? days) => days switch
    {
        null => Speech.Text("calls.always"), 7 => Speech.Text("calls.a-week"), 30 => Speech.Text("calls.a-month"), 90 => Speech.Text("calls.three-months"), 365 => Speech.Text("calls.a-year"),
        { } other => Speech.Many("calls.days", other),
    };

    /// <summary>Calls whose sound goes at once when this choice is made.</summary>
    public static IReadOnlyList<SavedCall> Old(IEnumerable<SavedCall> calls, int days, DateTime now) =>
        calls.Where(call => call is { Sound: > 0, Away: false } && call.Started < now.AddDays(-days)).ToList();

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", Local) + Speech.Text("calls.gb"),
        >= 10L << 20 => Speech.Text("common.mb", bytes >> 20),
        _ => (bytes / (double)(1L << 20)).ToString("0.0", Local) + Speech.Text("calls.mb"),
    };
}
