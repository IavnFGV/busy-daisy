using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about the minutes. Where the text goes is always said directly.</summary>
internal static class MinutesText
{
    public static string State(MinutesStatus? status) => status?.State switch
    {
        null or "off" => Speech.Of("Не ведётся", "Off"),
        "updating" => Speech.Of("Обновляет", "Updating"),
        "finishing" => Speech.Of("Сверяет весь разговор", "Checking the whole conversation"),
        "paused" => Speech.Of("Пауза", "Paused"),
        "retrying" => Speech.Of("Сбой, повторит сам", "Failed, will try again"),
        "failed" => Speech.Of("Остановился", "Stopped"),
        "done" => Speech.Of("Готов", "Ready"),
        "later" => Speech.Of("Составит после звонка", "Will be written after the call"),
        _ when status.UpdatedS is { } at => Speech.Of($"Обновлён на {Time(at)}", $"Updated at {Time(at)}"),
        _ => Speech.Of("Ждёт текста", "Waiting for text"),
    };

    public static string Route(MinutesStatus status, string name) => (status.Cloud, status.State) switch
    {
        // What a server of the user does with the text next is not known here.
        (false, _) when status.Provider == MinutesModel.OwnId => Speech.Of("Текст получает ваш сервер на этом компьютере", "Your server on this computer gets the text"),
        (false, _) => Speech.Of("Текст остаётся на этом компьютере", "The text stays on this computer"),
        (_, "paused" or "retrying" or "failed") => Speech.Of("Сейчас текст не уходит", "The text is not being sent now"),
        (_, "later") => Speech.Of($"Текст уйдёт {To(status.Provider, name)} после звонка", $"The text will be sent {To(status.Provider, name)} after the call"),
        (_, "done") => Speech.Of($"Текст звонка отправлен {To(status.Provider, name)}", $"The text of the call was sent {To(status.Provider, name)}"),
        _ => Speech.Of($"Текст уходит {To(status.Provider, name)}", $"The text is being sent {To(status.Provider, name)}"),
    };

    /// <summary>"в Gemini", but "на ваш сервер".</summary>
    public static string To(string? provider, string name) => provider == MinutesModel.OwnId ? Speech.Of("на ваш сервер", "to your server") : Speech.Of($"в {name}", $"to {name}");

    public static string Place(MinutesModel model) => model switch
    {
        { Ready: false, Own: true } => Speech.Of("Сначала нужен адрес", "An address is needed first"),
        { Ready: false, Codex: true } => Speech.Of("Codex не установлен", "Codex is not installed"),
        { Ready: false } => Speech.Of("Сначала нужен ключ", "A key is needed first"),
        { Codex: true } => Speech.Of("По подписке ChatGPT, один раз после звонка", "With a ChatGPT subscription, once after the call"),
        { Cloud: true, Own: true } => Speech.Of($"Текст уйдёт на {model.Address}", $"The text will be sent to {model.Address}"),
        { Cloud: true } => Speech.Of($"Текст уйдёт в {model.Name}", $"The text will be sent to {model.Name}"),
        { Own: true } => Speech.Of("Текст получит ваш сервер на этом компьютере", "Your server on this computer will get the text"),
        _ => Speech.Of("Текст останется здесь. Только темы и главное, после звонка", "The text stays here. Only topics and main points, after the call"),
    };

    /// <summary>What the user agrees to before a call. The own server is named by its address: it may have changed.</summary>
    public static string Consent(MinutesModel model) =>
        Speech.Of($"Разрешаю отправлять текст этого звонка {To(model.Id, model.Name)}", $"I allow sending the text of this call {To(model.Id, model.Name)}") + (model.Own ? $" {model.Address}" : "");

    /// <summary>What to know before the text goes there. Empty when the consent says it all.</summary>
    public static string Warning(MinutesModel model) => model.Codex
        ? Speech.Of("Текст уйдёт в OpenAI. Не отправляйте конфиденциальное. На личной подписке разговоры могут идти на обучение моделей: ", "The text will be sent to OpenAI. Do not send anything confidential. With a personal subscription conversations may be used to train models: ") +
          Speech.Of("это выключается в ChatGPT, Settings → Data Controls.", "you can turn this off in ChatGPT, Settings → Data Controls.")
        : model.Cloud ? Speech.Of("Не отправляйте конфиденциальное.", "Do not send anything confidential.") : "";

    /// <summary>The note before a call when the text stays here.</summary>
    public static string Stays(MinutesModel model) =>
        model.Own ? Place(model) + "." : Speech.Of("Текст остаётся на этом компьютере. После звонка будет короткий список: о чём говорили и основные моменты.", "The text stays on this computer. After the call you get a short list: what was discussed and the main points.");

    /// <summary>The line in the settings: where the text of a call goes when this connection keeps the minutes.</summary>
    public static string About(MinutesModel model) => model switch
    {
        { Own: true, Address: "" } => Speech.Of("Любой сервер, который понимает запросы в формате OpenAI: LM Studio, llama.cpp, vLLM или платный сервис.", "Any server that understands OpenAI-style requests: LM Studio, llama.cpp, vLLM or a paid service."),
        { Own: true, Place: "network" } => Speech.Of("Сервер в домашней сети. Текст уходит с этого компьютера, только если вы разрешили это для звонка.", "A server in the home network. The text leaves this computer only if you allowed it for the call."),
        { Own: true, Cloud: true } => Speech.Of("Сервер в интернете. Текст уходит туда, только если вы разрешили это для звонка.", "A server on the internet. The text is sent there only if you allowed it for the call."),
        { Own: true } => Speech.Of("Сервер на этом компьютере. Пересылает ли он текст дальше, программа не знает.", "A server on this computer. The program does not know whether it passes the text on."),
        { Id: "gemini" } => Speech.Of("Текст звонка уходит в Google, только если вы разрешили это для звонка. Час разговора стоит примерно 4 цента.", "The text of a call is sent to Google only if you allowed it for the call. An hour of conversation costs about 4 cents."),
        { Id: "claude" } => Speech.Of("Текст звонка уходит в Anthropic, только если вы разрешили это для звонка. На настоящем Claude протокол ещё не проверяли.", "The text of a call is sent to Anthropic only if you allowed it for the call. The minutes have not been tried on the real Claude yet."),
        { Id: "chatgpt" } => Speech.Of("Текст звонка уходит в OpenAI, только если вы разрешили это для звонка. На настоящем ChatGPT протокол ещё не проверяли.", "The text of a call is sent to OpenAI only if you allowed it for the call. The minutes have not been tried on the real ChatGPT yet."),
        { Codex: true, Address: "" } => Speech.Of("Codex не найден на этом компьютере. Установите его, войдите в ChatGPT и откройте «Ромашку» заново.", "Codex was not found on this computer. Install it, sign in to ChatGPT and open Busy Daisy again."),
        { Codex: true } => Speech.Of("Работает через ваш Codex и подписку ChatGPT, ключ не нужен. Расходует лимит Codex. Протокол составляется один раз, после звонка. ", "Works through your Codex and ChatGPT subscription, no key needed. Uses the Codex limit. The minutes are written once, after the call. ") + Warning(model),
        _ => Speech.Of($"Работает на этом компьютере, текст никуда не уходит. Нужны запущенная Ollama и модель {model.Model}. ", $"Works on this computer, the text goes nowhere. Ollama must be running and have the model {model.Model}. ") +
             Speech.Of("После звонка составляет короткий список: о чём говорили и основные моменты. Поручения и решения отдельно не выписывает.", "After the call it writes a short list: what was discussed and the main points. It does not list tasks and decisions separately."),
    };

    public static string Key(MinutesModel model) => model.Key switch
    {
        "saved" => Speech.Of("Ключ сохранён.", "The key is saved."),
        "memory" => Speech.Of("Ключ действует, пока открыта программа.", "The key works while the program is open."),
        "optional" => Speech.Of("Ключ не задан. Нужен, только если его просит сервер.", "No key is set. It is needed only if the server asks for one."),
        "none" => Speech.Of("Нужен ключ.", "A key is needed."),
        _ => "",
    };

    /// <summary>Why a key cannot be saved now: it would be kept for the saved address, not for the one in the field.</summary>
    public static string KeyWaits(MinutesModel model, string address) =>
        model.Own && address.Trim() != model.Address ? Speech.Of("Сначала сохраните сервер: ключ запоминается для его адреса.", "Save the server first: the key is remembered for its address.") : "";

    public static string Check(MinutesCheck? check) => check?.State switch
    {
        null => "",
        "checking" => Speech.Of("Проверяем…", "Checking…"),
        "ok" => Speech.Of($"Отвечает, {(check.Seconds ?? 0).ToString("0.0", CallsText.Local)} с.", $"It answers, {(check.Seconds ?? 0).ToString("0.0", CallsText.Local)} s."),
        _ => check.Message ?? Speech.Of("Не отвечает.", "No answer."),
    };

    public static readonly (int Seconds, string Name)[] Paces = [(60, Speech.Of("Раз в минуту", "Every minute")), (120, Speech.Of("Раз в 2 минуты", "Every 2 minutes")), (300, Speech.Of("Раз в 5 минут", "Every 5 minutes"))];

    public static readonly (string Id, string Name)[] Details = [("short", Speech.Of("Только главное", "Main points only")), ("usual", Speech.Of("Обычный", "Usual")), ("full", Speech.Of("Подробный", "Detailed"))];

    /// <summary>The money of this month. What is not known is said, not counted as nothing.</summary>
    public static string Month(MinutesOptions options)
    {
        if (options.SpentUsd is not { } spent)
            return Speech.Of("Счётчик расходов не читается, поэтому облачные модели не работают. Задайте потолок заново: счёт начнётся с нуля.", "The spending counter cannot be read, so cloud models do not work. Set the limit again: counting will start from zero.");
        var text = Speech.Of($"За этот месяц: {(spent > 0 ? "около " : "")}{Money(spent)}", $"This month: {(spent > 0 ? "about " : "")}{Money(spent)}") +
                   (options.LimitUsd is { } limit ? Speech.Of($" из {Money(limit)}.", $" of {Money(limit)}.") : Speech.Of(", потолка нет.", ", no limit."));
        return options.Unpriced == 0 ? text
            : Speech.Of($"{text} Ещё {options.Unpriced} {Plural(options.Unpriced, "запрос", "запроса", "запросов")} с неизвестной ценой, в сумму они не вошли.", $"{text} {options.Unpriced} more {(options.Unpriced == 1 ? "request" : "requests")} of unknown price are not included.");
    }

    public static string Money(double usd) =>
        usd is > 0 and < 0.01 ? Speech.Of("меньше 0,01 $", "less than $0.01") : usd.ToString("0.00", CallsText.Local) + " $";

    /// <summary>What the user typed as a limit: a comma and a dot both work. Null when it is not a sum.</summary>
    public static double? Limit(string text) =>
        double.TryParse(text.Trim().TrimEnd('$').Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out var usd) && usd is >= 0.01 and <= 10000 ? usd : null;

    public static string Usage(MinutesUsage usage, bool subscription = false)
    {
        if (usage.Requests == 0) return Speech.Of("Запросов ещё не было.", "There were no requests yet.");
        var requests = Speech.Of($"{usage.Requests} {Plural(usage.Requests, "запрос", "запроса", "запросов")}", $"{usage.Requests} {(usage.Requests == 1 ? "request" : "requests")}");
        return usage.CostUsd switch
        {
            null => Speech.Of($"За звонок: {requests}, цена неизвестна.", $"This call: {requests}, price unknown."),
            0 when subscription => Speech.Of($"За звонок: {requests}, из лимита Codex.", $"This call: {requests}, from the Codex limit."),
            0 => Speech.Of($"За звонок: {requests}, бесплатно.", $"This call: {requests}, free."),
            < 0.01 => Speech.Of($"За звонок: {requests}, меньше 0,01 $.", $"This call: {requests}, less than $0.01."),
            { } cost => Speech.Of($"За звонок: {requests}, около {cost:0.00} $.", $"This call: {requests}, about ${cost:0.00}."),
        };
    }

    public static string Held(int count) =>
        Speech.Of($"{count} {Plural(count, "реплика не отправлена", "реплики не отправлены", "реплик не отправлено")}: ", $"{count} {(count == 1 ? "phrase was not sent" : "phrases were not sent")}: ") +
        Speech.Of("сказано на паузе или до разрешения.", "said during the pause or before you allowed it.");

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
            live ? (Speech.Of("Сейчас обсуждают", "Discussed now"), topics.TakeLast(1).ToList()) : (Speech.Of("О чём говорили", "What was discussed"), topics),
            (Speech.Of("Основные моменты", "Main points"), Of("point")),
            (Speech.Of("Ждут ответа", "Waiting for an answer"), items.Where(item => item.Open).ToList()),
            (Speech.Of("Кто что делает", "Who does what"), Of("action")),
            (Speech.Of("Решения", "Decisions"), Of("decision")),
            (Speech.Of("Вопросы с ответом", "Answered questions"), items.Where(item => item.Kind == "question" && !item.Open).ToList()),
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
        "question" => Speech.Of("Вопрос", "Question"),
        "decision" => Speech.Of("Решили", "Decided"),
        "action" => Speech.Of("Поручение", "Task"),
        _ => "",
    };

    /// <summary>Titles with their lines, for a text. By kinds when asked or when there are no topics.</summary>
    private static IEnumerable<(string Title, string? Summary, IEnumerable<string> Lines)> Parts(IReadOnlyList<MinuteItem> items, bool flow)
    {
        if (!flow || Flow(items) is not { Count: > 0 } parts)
            return Sections(items, live: false).Select(section => (section.Title, (string?)null,
                section.Items.Select(item => $"- {item.Text}{Tail(item)}{(item.Summary == null ? "" : $" — {item.Summary}")}")));
        var result = parts.Select(part => (part.Topic?.Text ?? Speech.Of("В начале", "At the beginning"), part.Topic?.Summary,
            part.Items.Select(item => $"- {(Kind(item) is { Length: > 0 } kind ? kind + ": " : "")}{item.Text}{Tail(item)}")));
        return Tasks(items) is { Count: > 0 } tasks
            ? result.Append((Speech.Of("Кто что делает", "Who does what"), null, tasks.Select(item => $"- {item.Text}{Tail(item)}"))) : result;
    }

    public static string Count(int items) => Speech.Of($"{items} {Plural(items, "пункт", "пункта", "пунктов")}", $"{items} {(items == 1 ? "item" : "items")}");

    public static string Words(FeedRow row) =>
        row.Part.Text == "" ? Speech.Of("[не распознано]", "[not recognized]") : row.Part.Text + (row.Part.Incomplete ? Speech.Of(" [часть не распознана]", " [part not recognized]") : "");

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
        var people = feed.Where(row => row.Mine).Select(row => Speech.Of($"{row.Part.Label} (веду запись)", $"{row.Part.Label} (recording)")).Take(1).Concat(others);
        var text = new List<string> { started == null ? Speech.Of("# Расшифровка записи", "# Transcript of the recording") : Speech.Of("# Расшифровка звонка", "# Transcript of the call"), "" };
        if (started is { } at) text.Add(Speech.Of($"- Начало: {at.ToString("d MMMM yyyy, H:mm", CallsText.Local)}", $"- Start: {at.ToString("d MMMM yyyy, H:mm", CallsText.Local)}"));
        text.Add(Speech.Of($"- Длительность: {CallsText.Length((int)length)}", $"- Length: {CallsText.Length((int)length)}"));
        text.Add(Speech.Of($"- Участники: {string.Join(", ", people)}", $"- Participants: {string.Join(", ", people)}"));
        text.AddRange(["", Speech.Of("Текст распознан автоматически: в словах и именах бывают ошибки. Знак «?» у имени значит, что говорящий определён неуверенно. ", "The text was recognized automatically, so words and names may be wrong. A “?” next to a name means the speaker is uncertain. ") +
            Speech.Of("В скобках — время от начала записи.", "The time from the start of the recording is in brackets.")]);
        if (items.Count > 0)
        {
            text.AddRange(["", Speech.Of("## Протокол", "## Minutes"), "", Speech.Of("Его составила модель, часть пунктов мог исправить человек. Если он расходится с разговором, верен разговор.", "They were written by a model, and a person may have corrected some items. Where they differ from the conversation, trust the conversation.")]);
            foreach (var (title, summary, lines) in Parts(items, flow))
            {
                text.AddRange(["", $"### {title}", ""]);
                if (summary != null) text.AddRange([summary, ""]);
                text.AddRange(lines);
            }
        }
        text.AddRange(["", Speech.Of("## Разговор", "## Conversation"), ""]);
        // An empty line between the phrases, or Markdown would join them.
        text.Add(string.Join(Environment.NewLine + Environment.NewLine, feed.Select(row =>
            (row.Heading is { } heading ? $"### {heading}" + Environment.NewLine + Environment.NewLine : "") +
            Speech.Of($"[{Time(row.Part.Start)}] **{row.Part.Label}:** {Words(row)}{(row.Part.Overlap ? " [говорят одновременно]" : "")}", $"[{Time(row.Part.Start)}] **{row.Part.Label}:** {Words(row)}{(row.Part.Overlap ? " [speaking at once]" : "")}"))));
        return string.Join(Environment.NewLine, text);
    }

    private static string Tail(MinuteItem item) =>
        (item.Kind == "question" ? item.Answer == null ? Speech.Of(" — ответа нет", " — no answer") : $" — {item.Answer.Text}" : "") +
        (item.Owner == null ? "" : $" — {item.Owner.Label}") + (item.Due == null ? "" : Speech.Of($", срок: {item.Due}", $", due: {item.Due}")) +
        (item.Cancelled == null ? "" : Speech.Of(" (отменено)", " (cancelled)"));
}
