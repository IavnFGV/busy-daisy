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
        "later" => "Составит после звонка",
        _ when status.UpdatedS is { } at => $"Обновлён на {Time(at)}",
        _ => "Ждёт текста",
    };

    public static string Route(MinutesStatus status, string name) => (status.Cloud, status.State) switch
    {
        // What a server of the user does with the text next is not known here.
        (false, _) when status.Provider == MinutesModel.OwnId => "Текст получает ваш сервер на этом компьютере",
        (false, _) => "Текст остаётся на этом компьютере",
        (_, "paused" or "retrying" or "failed") => "Сейчас текст не уходит",
        (_, "later") => $"Текст уйдёт {To(status.Provider, name)} после звонка",
        (_, "done") => $"Текст звонка отправлен {To(status.Provider, name)}",
        _ => $"Текст уходит {To(status.Provider, name)}",
    };

    /// <summary>"в Gemini", but "на ваш сервер".</summary>
    public static string To(string? provider, string name) => provider == MinutesModel.OwnId ? "на ваш сервер" : $"в {name}";

    public static string Place(MinutesModel model) => model switch
    {
        { Ready: false, Own: true } => "Сначала нужен адрес",
        { Ready: false, Codex: true } => "Codex не установлен",
        { Ready: false } => "Сначала нужен ключ",
        { Codex: true } => "По подписке ChatGPT, один раз после звонка",
        { Cloud: true, Own: true } => $"Текст уйдёт на {model.Address}",
        { Cloud: true } => $"Текст уйдёт в {model.Name}",
        { Own: true } => "Текст получит ваш сервер на этом компьютере",
        _ => "Текст останется здесь. Только темы и главное, после звонка",
    };

    /// <summary>What the user agrees to before a call. The own server is named by its address: it may have changed.</summary>
    public static string Consent(MinutesModel model) =>
        $"Разрешаю отправлять текст этого звонка {To(model.Id, model.Name)}" + (model.Own ? $" {model.Address}" : "");

    /// <summary>What to know before the text goes there. Empty when the consent says it all.</summary>
    public static string Warning(MinutesModel model) => model.Codex
        ? "Текст уйдёт в OpenAI. Не отправляйте конфиденциальное. На личной подписке разговоры могут идти на обучение моделей: " +
          "это выключается в ChatGPT, Settings → Data Controls."
        : model.Cloud ? "Не отправляйте конфиденциальное." : "";

    /// <summary>The note before a call when the text stays here.</summary>
    public static string Stays(MinutesModel model) =>
        model.Own ? Place(model) + "." : "Текст остаётся на этом компьютере. После звонка будет короткий список: о чём говорили и основные моменты.";

    /// <summary>The line in the settings: where the text of a call goes when this connection keeps the minutes.</summary>
    public static string About(MinutesModel model) => model switch
    {
        { Own: true, Address: "" } => "Любой сервер, который понимает запросы в формате OpenAI: LM Studio, llama.cpp, vLLM или платный сервис.",
        { Own: true, Place: "network" } => "Сервер в домашней сети. Текст уходит с этого компьютера, только если вы разрешили это для звонка.",
        { Own: true, Cloud: true } => "Сервер в интернете. Текст уходит туда, только если вы разрешили это для звонка.",
        { Own: true } => "Сервер на этом компьютере. Пересылает ли он текст дальше, программа не знает.",
        { Id: "gemini" } => "Текст звонка уходит в Google, только если вы разрешили это для звонка. Час разговора стоит примерно 4 цента.",
        { Id: "claude" } => "Текст звонка уходит в Anthropic, только если вы разрешили это для звонка. На настоящем Claude протокол ещё не проверяли.",
        { Id: "chatgpt" } => "Текст звонка уходит в OpenAI, только если вы разрешили это для звонка. На настоящем ChatGPT протокол ещё не проверяли.",
        { Codex: true, Address: "" } => "Codex не найден на этом компьютере. Установите его, войдите в ChatGPT и откройте «Стенограф» заново.",
        { Codex: true } => "Работает через ваш Codex и подписку ChatGPT, ключ не нужен. Расходует лимит Codex. Протокол составляется один раз, после звонка. " + Warning(model),
        _ => $"Работает на этом компьютере, текст никуда не уходит. Нужны запущенная Ollama и модель {model.Model}. " +
             "После звонка составляет короткий список: о чём говорили и основные моменты. Поручения и решения отдельно не выписывает.",
    };

    public static string Key(MinutesModel model) => model.Key switch
    {
        "saved" => "Ключ сохранён.",
        "memory" => "Ключ действует, пока открыта программа.",
        "optional" => "Ключ не задан. Нужен, только если его просит сервер.",
        "none" => "Нужен ключ.",
        _ => "",
    };

    /// <summary>Why a key cannot be saved now: it would be kept for the saved address, not for the one in the field.</summary>
    public static string KeyWaits(MinutesModel model, string address) =>
        model.Own && address.Trim() != model.Address ? "Сначала сохраните сервер: ключ запоминается для его адреса." : "";

    public static string Check(MinutesCheck? check) => check?.State switch
    {
        null => "",
        "checking" => "Проверяем…",
        "ok" => $"Отвечает, {(check.Seconds ?? 0).ToString("0.0", CallsText.Russian)} с.",
        _ => check.Message ?? "Не отвечает.",
    };

    public static readonly (int Seconds, string Name)[] Paces = [(60, "Раз в минуту"), (120, "Раз в 2 минуты"), (300, "Раз в 5 минут")];

    public static readonly (string Id, string Name)[] Details = [("short", "Только главное"), ("usual", "Обычный"), ("full", "Подробный")];

    /// <summary>The money of this month. What is not known is said, not counted as nothing.</summary>
    public static string Month(MinutesOptions options)
    {
        if (options.SpentUsd is not { } spent)
            return "Счётчик расходов не читается, поэтому облачные модели не работают. Задайте потолок заново: счёт начнётся с нуля.";
        var text = $"За этот месяц: {(spent > 0 ? "около " : "")}{Money(spent)}" +
                   (options.LimitUsd is { } limit ? $" из {Money(limit)}." : ", потолка нет.");
        return options.Unpriced == 0 ? text
            : $"{text} Ещё {options.Unpriced} {Plural(options.Unpriced, "запрос", "запроса", "запросов")} с неизвестной ценой, в сумму они не вошли.";
    }

    public static string Money(double usd) =>
        usd is > 0 and < 0.01 ? "меньше 0,01 $" : usd.ToString("0.00", CallsText.Russian) + " $";

    /// <summary>What the user typed as a limit: a comma and a dot both work. Null when it is not a sum.</summary>
    public static double? Limit(string text) =>
        double.TryParse(text.Trim().TrimEnd('$').Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out var usd) && usd is >= 0.01 and <= 10000 ? usd : null;

    public static string Usage(MinutesUsage usage, bool subscription = false)
    {
        if (usage.Requests == 0) return "Запросов ещё не было.";
        var requests = $"{usage.Requests} {Plural(usage.Requests, "запрос", "запроса", "запросов")}";
        return usage.CostUsd switch
        {
            null => $"За звонок: {requests}, цена неизвестна.",
            0 when subscription => $"За звонок: {requests}, из лимита Codex.",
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
            ("Основные моменты", Of("point")),
            ("Ждут ответа", items.Where(item => item.Open).ToList()),
            ("Кто что делает", Of("action")),
            ("Решения", Of("decision")),
            ("Вопросы с ответом", items.Where(item => item.Kind == "question" && !item.Open).ToList()),
        };
        return sections.Where(section => section.Item2.Count > 0);
    }

    /// <summary>The minutes in the order of the conversation: a topic and what was said in it. The core sends them in this order.
    /// The first topic is null when something was said before it. Empty without topics: then there is nothing to follow.</summary>
    public static IReadOnlyList<(MinuteItem? Topic, IReadOnlyList<MinuteItem> Items)> Flow(IReadOnlyList<MinuteItem> items)
    {
        if (items.All(item => item.Kind != "topic")) return [];
        var parts = new List<(MinuteItem?, List<MinuteItem>)>();
        foreach (var item in items)
            if (item.Kind == "topic") parts.Add((item, []));
            else
            {
                if (parts.Count == 0) parts.Add((null, []));
                parts[^1].Item2.Add(item);
            }
        return parts.Select(part => (part.Item1, (IReadOnlyList<MinuteItem>)part.Item2)).ToList();
    }

    /// <summary>The tasks once more, after the whole flow.</summary>
    public static IReadOnlyList<MinuteItem> Tasks(IReadOnlyList<MinuteItem> items) =>
        items.Where(item => item.Kind == "action" && item.Cancelled == null).ToList();

    public static string Kind(MinuteItem item) => item.Kind switch
    {
        "question" => "Вопрос",
        "decision" => "Решили",
        "action" => "Поручение",
        _ => "",
    };

    /// <summary>Titles with their lines, for a text. By kinds when asked or when there are no topics.</summary>
    private static IEnumerable<(string Title, string? Summary, IEnumerable<string> Lines)> Parts(IReadOnlyList<MinuteItem> items, bool flow)
    {
        if (!flow || Flow(items) is not { Count: > 0 } parts)
            return Sections(items, live: false).Select(section => (section.Title, (string?)null,
                section.Items.Select(item => $"- {item.Text}{Tail(item)}{(item.Summary == null ? "" : $" — {item.Summary}")}")));
        var result = parts.Select(part => (part.Topic?.Text ?? "В начале", part.Topic?.Summary,
            part.Items.Select(item => $"- {(Kind(item) is { Length: > 0 } kind ? kind + ": " : "")}{item.Text}{Tail(item)}")));
        return Tasks(items) is { Count: > 0 } tasks
            ? result.Append(("Кто что делает", null, tasks.Select(item => $"- {item.Text}{Tail(item)}"))) : result;
    }

    public static string Count(int items) => $"{items} {Plural(items, "пункт", "пункта", "пунктов")}";

    public static string Words(FeedRow row) =>
        row.Part.Text == "" ? "[не распознано]" : row.Part.Text + (row.Part.Incomplete ? " [часть не распознана]" : "");

    /// <summary>The conversation for another program.</summary>
    public static string Copy(IEnumerable<FeedRow> feed) => string.Join(Environment.NewLine,
        feed.Select(row => (row.Heading is { } heading ? heading + Environment.NewLine : "") +
            $"[{Time(row.Part.Start)}] {row.Part.Label}: {Words(row)}"));

    /// <summary>The minutes for another program.</summary>
    public static string Copy(IReadOnlyList<MinuteItem> items, bool flow = false) => string.Join(Environment.NewLine + Environment.NewLine,
        Parts(items, flow).Select(part => string.Join(Environment.NewLine,
            new[] { part.Title, part.Summary }.OfType<string>().Concat(part.Lines))));

    /// <summary>The whole call for Claude, ChatGPT and the like: they must know what they read and how far to trust it.</summary>
    /// <param name="started">Null for a recording from a file: nobody knows when it was made.</param>
    public static string ForAi(DateTime? started, double length, IReadOnlyList<Speaker> speakers, IReadOnlyList<MinuteItem> items,
        IReadOnlyCollection<FeedRow> feed, bool flow = false)
    {
        var others = speakers.Where(speaker => speaker.Count > 0).Select(speaker => speaker.Name).ToList();
        if (others.Count == 0) others = feed.Where(row => !row.Mine).Select(row => row.Part.Label).Distinct().ToList();
        var people = feed.Where(row => row.Mine).Select(row => $"{row.Part.Label} (веду запись)").Take(1).Concat(others);
        var text = new List<string> { started == null ? "# Расшифровка записи" : "# Расшифровка звонка", "" };
        if (started is { } at) text.Add($"- Начало: {at.ToString("d MMMM yyyy, H:mm", CallsText.Russian)}");
        text.Add($"- Длительность: {CallsText.Length((int)length)}");
        text.Add($"- Участники: {string.Join(", ", people)}");
        text.AddRange(["", "Текст распознан автоматически: в словах и именах бывают ошибки. Знак «?» у имени значит, что говорящий определён неуверенно. " +
            "В скобках — время от начала записи."]);
        if (items.Count > 0)
        {
            text.AddRange(["", "## Протокол", "", "Его составила модель, часть пунктов мог исправить человек. Если он расходится с разговором, верен разговор."]);
            foreach (var (title, summary, lines) in Parts(items, flow))
            {
                text.AddRange(["", $"### {title}", ""]);
                if (summary != null) text.AddRange([summary, ""]);
                text.AddRange(lines);
            }
        }
        text.AddRange(["", "## Разговор", ""]);
        // An empty line between the phrases, or Markdown would join them.
        text.Add(string.Join(Environment.NewLine + Environment.NewLine, feed.Select(row =>
            (row.Heading is { } heading ? $"### {heading}" + Environment.NewLine + Environment.NewLine : "") +
            $"[{Time(row.Part.Start)}] **{row.Part.Label}:** {Words(row)}{(row.Part.Overlap ? " [говорят одновременно]" : "")}")));
        return string.Join(Environment.NewLine, text);
    }

    private static string Tail(MinuteItem item) =>
        (item.Kind == "question" ? item.Answer == null ? " — ответа нет" : $" — {item.Answer.Text}" : "") +
        (item.Owner == null ? "" : $" — {item.Owner.Label}") + (item.Due == null ? "" : $", срок: {item.Due}") +
        (item.Cancelled == null ? "" : " (отменено)");
}
