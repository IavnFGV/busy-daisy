using System.Globalization;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about saved calls.</summary>
internal static class CallsText
{
    internal static readonly CultureInfo Russian = new("ru-RU");

    public static string Title(DateTime started, DateTime now) => (now.Date - started.Date).Days switch
    {
        0 => $"Сегодня, {started:H:mm}",
        1 => $"Вчера, {started:H:mm}",
        _ => started.ToString(started.Year == now.Year ? "d MMMM, H:mm" : "d MMMM yyyy, H:mm", Russian),
    };

    public static string Length(int seconds) => seconds switch
    {
        < 60 => $"{seconds} с",
        < 3600 => $"{seconds / 60} мин",
        _ => $"{seconds / 3600} ч {seconds % 3600 / 60:00} мин",
    };

    public static string Facts(SavedCall call, bool shown)
    {
        var facts = new List<string> { Length(call.LengthS) };
        if (call.Sound > 0) facts.Add(Size(call.Bytes));
        if (call.Minutes) facts.Add("есть протокол");
        if (call.Sound == 0) facts.Add("звука уже нет");
        if (call.Away) facts.Add("файлы в OneDrive, сначала скачаются");
        if (shown) facts.Add("открыт сейчас");
        return string.Join(", ", facts);
    }

    public static string Days(int? days) => days switch
    {
        null => "Всегда", 7 => "Неделю", 30 => "Месяц", 90 => "Три месяца", 365 => "Год",
        { } other => $"{other} {MinutesText.Plural(other, "день", "дня", "дней")}",
    };

    /// <summary>Calls whose sound goes at once when this choice is made.</summary>
    public static IReadOnlyList<SavedCall> Old(IEnumerable<SavedCall> calls, int days, DateTime now) =>
        calls.Where(call => call is { Sound: > 0, Away: false } && call.Started < now.AddDays(-days)).ToList();

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", Russian) + " ГБ",
        >= 10L << 20 => $"{bytes >> 20} МБ",
        _ => (bytes / (double)(1L << 20)).ToString("0.0", Russian) + " МБ",
    };
}
