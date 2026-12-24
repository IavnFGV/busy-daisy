using System.Globalization;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about saved calls.</summary>
internal static class CallsText
{
    internal static CultureInfo Local { get; } = new(Speech.Russian ? "ru-RU" : "en-GB");

    internal static string Quoted(string name) => Speech.Of($"«{name}»", $"“{name}”");

    /// <summary>For the middle of a phrase. Only the first letter: English months keep theirs.</summary>
    internal static string Lower(string text) => text.Length == 0 ? text : char.ToLower(text[0], Local) + text[1..];

    public static string Title(DateTime started, DateTime now) => (now.Date - started.Date).Days switch
    {
        0 => Speech.Of($"Сегодня, {started:H:mm}", $"Today, {started:H:mm}"),
        1 => Speech.Of($"Вчера, {started:H:mm}", $"Yesterday, {started:H:mm}"),
        _ => started.ToString(started.Year == now.Year ? "d MMMM, H:mm" : "d MMMM yyyy, H:mm", Local),
    };

    public static string Length(int seconds) => seconds switch
    {
        < 60 => Speech.Of($"{seconds} с", $"{seconds} s"),
        < 3600 => Speech.Of($"{seconds / 60} мин", $"{seconds / 60} min"),
        _ => Speech.Of($"{seconds / 3600} ч {seconds % 3600 / 60:00} мин", $"{seconds / 3600} h {seconds % 3600 / 60:00} min"),
    };

    /// <summary>A recording from a file is known by the name of the file, a call by its day.</summary>
    public static string Name(SavedCall call, DateTime now) => call.File?.Source?.Name ?? Title(call.Started, now);

    public static string Facts(SavedCall call, bool shown, DateTime now)
    {
        var facts = new List<string>();
        if (call.Imported) facts.AddRange([Speech.Of("Из файла", "From a file"), Lower(Title(call.Started, now))]);
        if (!call.Imported || call.LengthS > 0) facts.Add(Length(call.LengthS));
        if (call.Sound > 0) facts.Add(Size(call.Bytes));
        if (call.Minutes) facts.Add(Speech.Of("есть протокол", "has minutes"));
        if (call.Sound == 0 && !call.Imported) facts.Add(Speech.Of("звука уже нет", "the sound is gone"));
        if (call.Away) facts.Add(call.Imported ? Speech.Of("часть данных в облаке", "part of the data is in the cloud") : Speech.Of("файлы в OneDrive, сначала скачаются", "files are in OneDrive and will be downloaded first"));
        if (shown) facts.Add(Speech.Of("открыт сейчас", "open now"));
        return string.Join(", ", facts);
    }

    /// <summary>What goes with a call that is thrown away.</summary>
    public static string Deleting(SavedCall call) => (call.Imported ? Speech.Of("Текст и протокол", "The text and the minutes") : Speech.Of("Звук, текст и протокол", "The sound, the text and the minutes")) +
        Speech.Of(" уйдут в корзину Windows. Пока она не очищена, их можно вернуть.", " will go to the Windows Recycle Bin. You can bring them back until it is emptied.") +
        (call.Imported ? Speech.Of(" Сам исходный файл останется на своём месте.", " The original file will stay where it is.") : "");

    public static string Days(int? days) => days switch
    {
        null => Speech.Of("Всегда", "Always"), 7 => Speech.Of("Неделю", "A week"), 30 => Speech.Of("Месяц", "A month"), 90 => Speech.Of("Три месяца", "Three months"), 365 => Speech.Of("Год", "A year"),
        { } other => Speech.Of($"{other} {MinutesText.Plural(other, "день", "дня", "дней")}", $"{other} {(other == 1 ? "day" : "days")}"),
    };

    /// <summary>Calls whose sound goes at once when this choice is made.</summary>
    public static IReadOnlyList<SavedCall> Old(IEnumerable<SavedCall> calls, int days, DateTime now) =>
        calls.Where(call => call is { Sound: > 0, Away: false } && call.Started < now.AddDays(-days)).ToList();

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", Local) + Speech.Of(" ГБ", " GB"),
        >= 10L << 20 => Speech.Of($"{bytes >> 20} МБ", $"{bytes >> 20} MB"),
        _ => (bytes / (double)(1L << 20)).ToString("0.0", Local) + Speech.Of(" МБ", " MB"),
    };
}
