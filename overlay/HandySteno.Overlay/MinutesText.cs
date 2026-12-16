using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about the minutes. Where the text goes is always said directly.</summary>
internal static class MinutesText
{
    public static string State(MinutesStatus? status) => status?.State switch
    {
        null or "off" => "Не ведётся",
        "updating" => "Обновляет",
        "finishing" => "Сверяет весь разговор",
        "paused" => "Пауза",
        "retrying" => "Сбой, повторит сам",
        "failed" => "Остановился",
        "done" => "Готов",
        _ when status.UpdatedS is { } at => $"Обновлён на {Time(at)}",
        _ => "Ждёт текста",
    };

    public static string Route(MinutesStatus status, string name) => (status.Cloud, status.State) switch
    {
        (false, _) => "Текст остаётся на этом компьютере",
        (_, "paused" or "retrying" or "failed") => "Сейчас текст не уходит",
        (_, "done") => $"Текст звонка отправлен в {name}",
        _ => $"Текст уходит в {name}",
    };

    public static string Place(MinutesModel model) =>
        model.Cloud ? $"Текст уйдёт в {model.Name}" : "Текст останется здесь. Находит заметно меньше";

    public static string Usage(MinutesUsage usage)
    {
        if (usage.Requests == 0) return "Запросов ещё не было.";
        var requests = $"{usage.Requests} {Plural(usage.Requests, "запрос", "запроса", "запросов")}";
        return usage.CostUsd switch
        {
            null => $"За звонок: {requests}, цена неизвестна.",
            0 => $"За звонок: {requests}, бесплатно.",
            < 0.01 => $"За звонок: {requests}, меньше 0,01 $.",
            { } cost => $"За звонок: {requests}, около {cost:0.00} $.",
        };
    }

    public static string Held(int count) =>
        $"{count} {Plural(count, "реплика не отправлена", "реплики не отправлены", "реплик не отправлено")}: " +
        "сказано на паузе или до разрешения.";

    public static string Plural(int count, string one, string few, string many) =>
        (count % 100) is >= 11 and <= 14 ? many : (count % 10) switch { 1 => one, >= 2 and <= 4 => few, _ => many };

    public static string Time(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{time.Minutes}:{time:ss}";
    }

    /// <summary>Sections of the panel. During the call only the present topic matters, and open questions come first.</summary>
    public static IEnumerable<(string Title, IReadOnlyList<MinuteItem> Items)> Sections(IReadOnlyList<MinuteItem> items, bool live)
    {
        IReadOnlyList<MinuteItem> Of(string kind) => items.Where(item => item.Kind == kind).ToList();
        var topics = Of("topic");
        var sections = new (string, IReadOnlyList<MinuteItem>)[]
        {
            live ? ("Сейчас обсуждают", topics.TakeLast(1).ToList()) : ("О чём говорили", topics),
            ("Ждут ответа", items.Where(item => item.Open).ToList()),
            ("Кто что делает", Of("action")),
            ("Решения", Of("decision")),
            ("Вопросы с ответом", items.Where(item => item.Kind == "question" && !item.Open).ToList()),
        };
        return sections.Where(section => section.Item2.Count > 0);
    }

    public static string Count(int items) => $"{items} {Plural(items, "пункт", "пункта", "пунктов")}";

    public static string Words(FeedRow row) => row.Part.Text == "" ? "не распознано" : row.Part.Text;

    /// <summary>The conversation for another program.</summary>
    public static string Copy(IEnumerable<FeedRow> feed) => string.Join(Environment.NewLine,
        feed.Select(row => $"[{Time(row.Part.Start)}] {row.Part.Label}: {Words(row)}"));

    /// <summary>The minutes for another program.</summary>
    public static string Copy(IReadOnlyList<MinuteItem> items) => string.Join(Environment.NewLine + Environment.NewLine,
        Sections(items, live: false).Select(section => section.Title + Environment.NewLine + string.Join(Environment.NewLine,
            section.Items.Select(item => $"- {item.Text}{Tail(item)}"))));

    private static string Tail(MinuteItem item) =>
        (item.Kind == "question" ? item.Answer == null ? " — ответа нет" : $" — {item.Answer.Text}" : "") +
        (item.Owner == null ? "" : $" — {item.Owner.Label}") + (item.Due == null ? "" : $", срок: {item.Due}") +
        (item.Cancelled == null ? "" : " (отменено)");
}
