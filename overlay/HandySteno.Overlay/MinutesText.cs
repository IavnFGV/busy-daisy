using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Words about the minutes. Where the text goes is always said directly.</summary>
internal static class MinutesText
{
    public static string State(MinutesStatus? status) => status?.State switch
    {
        null or "off" => Speech.Text("minutes.off"),
        "updating" => Speech.Text("minutes.updating"),
        "finishing" => Speech.Text("minutes.checking-the-whole-conversation"),
        "paused" => Speech.Text("minutes.paused"),
        "retrying" => Speech.Text("minutes.failed-will-try-again"),
        "failed" => Speech.Text("minutes.stopped"),
        "done" => Speech.Text("minutes.ready"),
        "later" => Speech.Text("minutes.will-be-written-after"),
        _ when status.UpdatedS is { } at => Speech.Text("minutes.updated-at", Time(at)),
        _ => Speech.Text("minutes.waiting-for-text"),
    };

    public static string Route(MinutesStatus status, string name) => (status.Cloud, status.State) switch
    {
        // What a server of the user does with the text next is not known here.
        (false, _) when status.Provider == MinutesModel.OwnId => Speech.Text("minutes.your-server-on-this-computer"),
        (false, _) => Speech.Text("minutes.the-text-stays"),
        (_, "paused" or "retrying" or "failed") => Speech.Text("minutes.the-text-is-not-being"),
        (_, "later") => Speech.Text("minutes.the-text-will-be-sent-after", To(status.Provider, name)),
        (_, "done") => Speech.Text("minutes.the-text-of-the-call", To(status.Provider, name)),
        _ => Speech.Text("minutes.the-text-is-being-sent", To(status.Provider, name)),
    };

    /// <summary>"в Gemini", but "на ваш сервер".</summary>
    public static string To(string? provider, string name) => provider == MinutesModel.OwnId ? Speech.Text("minutes.to-your-server") : Speech.Text("minutes.to", name);

    public static string Place(MinutesModel model) => model switch
    {
        { Ready: false, Own: true } => Speech.Text("minutes.an-address-is-needed-first"),
        { Ready: false, Codex: true } => Speech.Text("minutes.codex-is-not-installed"),
        { Ready: false } => Speech.Text("minutes.a-key-is-needed-first"),
        { Codex: true } => Speech.Text("minutes.with-a-chatgpt-subscription-once"),
        { Cloud: true, Own: true } => Speech.Text("minutes.the-text-will-be-sent-to", model.Address),
        { Cloud: true } => Speech.Text("minutes.the-text-will-be-sent-named", model.Name),
        { Own: true } => Speech.Text("minutes.your-server-on-this-computer-will-get"),
        _ => Speech.Text("minutes.the-text-stays-here-only"),
    };

    /// <summary>What the user agrees to before a call. The own server is named by its address: it may have changed.</summary>
    public static string Consent(MinutesModel model) =>
        Speech.Text("minutes.i-allow-sending-the-text", To(model.Id, model.Name)) + (model.Own ? $" {model.Address}" : "");

    /// <summary>What to know before the text goes there. Empty when the consent says it all.</summary>
    public static string Warning(MinutesModel model) => model.Codex
        ? Speech.Text("minutes.the-text-will-be-sent-to-openai") +
          Speech.Text("minutes.you-can-turn-this-off")
        : model.Cloud ? Speech.Text("minutes.do-not-send-anything-confidential") : "";

    /// <summary>The note before a call when the text stays here.</summary>
    public static string Stays(MinutesModel model) =>
        model.Own ? Place(model) + "." : Speech.Text("minutes.the-text-stays-on-this-computer");

    /// <summary>The line in the settings: where the text of a call goes when this connection keeps the minutes.</summary>
    public static string About(MinutesModel model) => model switch
    {
        { Own: true, Address: "" } => Speech.Text("minutes.any-server-that-understands-openai"),
        { Own: true, Place: "network" } => Speech.Text("minutes.a-server-in-the-home"),
        { Own: true, Cloud: true } => Speech.Text("minutes.a-server-on-the-internet"),
        { Own: true } => Speech.Text("minutes.a-server-on-this-computer"),
        { Id: "gemini" } => Speech.Text("minutes.the-text-of-a-call"),
        { Id: "claude" } => Speech.Text("minutes.the-text-of-a-call-is-sent"),
        { Id: "chatgpt" } => Speech.Text("minutes.the-text-of-a-call-is-sent-to-openai"),
        { Codex: true, Address: "" } => Speech.Text("minutes.codex-was-not-found"),
        { Codex: true } => Speech.Text("minutes.works-through-your-codex") + Warning(model),
        _ => Speech.Text("minutes.works-on-this-computer", model.Model) +
             Speech.Text("minutes.after-the-call-it-writes"),
    };

    public static string Key(MinutesModel model) => model.Key switch
    {
        "saved" => Speech.Text("minutes.the-key-is-saved"),
        "memory" => Speech.Text("minutes.the-key-works-while"),
        "optional" => Speech.Text("minutes.no-key-is-set"),
        "none" => Speech.Text("minutes.a-key-is-needed"),
        _ => "",
    };

    /// <summary>Why a key cannot be saved now: it would be kept for the saved address, not for the one in the field.</summary>
    public static string KeyWaits(MinutesModel model, string address) =>
        model.Own && address.Trim() != model.Address ? Speech.Text("minutes.save-the-server-first") : "";

    public static string Check(MinutesCheck? check) => check?.State switch
    {
        null => "",
        "checking" => Speech.Text("minutes.checking"),
        "ok" => Speech.Text("minutes.it-answers-s", (check.Seconds ?? 0).ToString("0.0", CallsText.Local)),
        _ => check.Message ?? Speech.Text("minutes.no-answer"),
    };

    public static (int Seconds, string Name)[] Paces => [(60, Speech.Text("minutes.every-minute")), (120, Speech.Text("minutes.every-2-minutes")), (300, Speech.Text("minutes.every-5-minutes"))];

    public static (string Id, string Name)[] Details => [("short", Speech.Text("minutes.main-points-only")), ("usual", Speech.Text("minutes.usual-title")), ("full", Speech.Text("minutes.detailed"))];

    /// <summary>The money of this month. What is not known is said, not counted as nothing.</summary>
    public static string Month(MinutesOptions options)
    {
        if (options.SpentUsd is not { } spent)
            return Speech.Text("minutes.the-spending-counter-cannot");
        var text = Speech.Text(spent > 0 ? "minutes.month-about" : "minutes.month", Money(spent)) +
                   (options.LimitUsd is { } limit ? Speech.Text("minutes.of", Money(limit)) : Speech.Text("minutes.no-limit"));
        return options.Unpriced == 0 ? text
            : Speech.Many("minutes.unpriced", options.Unpriced, text);
    }

    public static string Money(double usd) =>
        usd is > 0 and < 0.01 ? Speech.Text("minutes.less-than-0-01") : usd.ToString("0.00", CallsText.Local) + " $";

    /// <summary>What the user typed as a limit: a comma and a dot both work. Null when it is not a sum.</summary>
    public static double? Limit(string text) =>
        double.TryParse(text.Trim().TrimEnd('$').Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out var usd) && usd is >= 0.01 and <= 10000 ? usd : null;

    public static string Usage(MinutesUsage usage, bool subscription = false)
    {
        if (usage.Requests == 0) return Speech.Text("minutes.there-were-no-requests-yet");
        var requests = Speech.Many("minutes.requests", usage.Requests);
        return usage.CostUsd switch
        {
            null => Speech.Text("minutes.this-call-price-unknown", requests),
            0 when subscription => Speech.Text("minutes.this-call-from-the-codex", requests),
            0 => Speech.Text("minutes.this-call-free", requests),
            < 0.01 => Speech.Text("minutes.this-call-less-than-0", requests),
            { } cost => Speech.Text("minutes.this-call-about", requests, $"{cost:0.00}"),
        };
    }

    public static string Held(int count) =>
        Speech.Many("minutes.held", count) +
        Speech.Text("minutes.said-during-the-pause");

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
            live ? (Speech.Text("minutes.discussed-now"), topics.TakeLast(1).ToList()) : (Speech.Text("minutes.what-was-discussed"), topics),
            (Speech.Text("minutes.main-points"), Of("point")),
            (Speech.Text("minutes.waiting-for-an-answer"), items.Where(item => item.Open).ToList()),
            (Speech.Text("minutes.who-does-what"), Of("action")),
            (Speech.Text("minutes.decisions"), Of("decision")),
            (Speech.Text("minutes.answered-questions"), items.Where(item => item.Kind == "question" && !item.Open).ToList()),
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
        "question" => Speech.Text("minutes.question"),
        "decision" => Speech.Text("minutes.decided"),
        "action" => Speech.Text("minutes.task"),
        _ => "",
    };

    /// <summary>Titles with their lines, for a text. By kinds when asked or when there are no topics.</summary>
    private static IEnumerable<(string Title, string? Summary, IEnumerable<string> Lines)> Parts(IReadOnlyList<MinuteItem> items, bool flow)
    {
        if (!flow || Flow(items) is not { Count: > 0 } parts)
            return Sections(items, live: false).Select(section => (section.Title, (string?)null,
                section.Items.Select(item => $"- {item.Text}{Tail(item)}{(item.Summary == null ? "" : $" — {item.Summary}")}")));
        var result = parts.Select(part => (part.Topic?.Text ?? Speech.Text("minutes.at-the-beginning"), part.Topic?.Summary,
            part.Items.Select(item => $"- {(Kind(item) is { Length: > 0 } kind ? kind + ": " : "")}{item.Text}{Tail(item)}")));
        return Tasks(items) is { Count: > 0 } tasks
            ? result.Append((Speech.Text("minutes.who-does-what"), null, tasks.Select(item => $"- {item.Text}{Tail(item)}"))) : result;
    }

    public static string Count(int items) => Speech.Many("minutes.items", items);

    /// <summary>Instead of the words of a phrase without text. A long place says where it ends (#300).</summary>
    public static string Unheard(FeedRow row) =>
        row.Unheard ? Speech.Text("feed.not-recognized-until", Time(row.Part.End!.Value)) : Speech.Text("feed.not-recognized");

    public static string Words(FeedRow row) =>
        row.Unheard ? Speech.Text("minutes.not-recognized-until", Time(row.Part.End!.Value))
        : row.Part.Text == "" ? Speech.Text("minutes.not-recognized") : row.Part.Text + (row.Part.Incomplete ? Speech.Text("minutes.part-not-recognized") : "");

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
        var people = feed.Where(row => row.Mine).Select(row => Speech.Text("minutes.recording", row.Part.Label)).Take(1).Concat(others);
        var text = new List<string> { started == null ? Speech.Text("minutes.transcript-of-the-recording") : Speech.Text("minutes.transcript-of-the-call"), "" };
        if (started is { } at) text.Add(Speech.Text("minutes.start", at.ToString("d MMMM yyyy, H:mm", CallsText.Local)));
        text.Add(Speech.Text("minutes.length", CallsText.Length((int)length)));
        text.Add(Speech.Text("minutes.participants", string.Join(", ", people)));
        text.AddRange(["", Speech.Text("minutes.the-text-was-recognized-automatically") +
            Speech.Text("minutes.the-time-from-the-start")]);
        if (items.Count > 0)
        {
            text.AddRange(["", Speech.Text("minutes.minutes-after"), "", Speech.Text("minutes.they-were-written")]);
            foreach (var (title, summary, lines) in Parts(items, flow))
            {
                text.AddRange(["", $"### {title}", ""]);
                if (summary != null) text.AddRange([summary, ""]);
                text.AddRange(lines);
            }
        }
        text.AddRange(["", Speech.Text("minutes.conversation"), ""]);
        // An empty line between the phrases, or Markdown would join them.
        text.Add(string.Join(Environment.NewLine + Environment.NewLine, feed.Select(row =>
            (row.Heading is { } heading ? $"### {heading}" + Environment.NewLine + Environment.NewLine : "") +
            $"[{Time(row.Part.Start)}] **{row.Part.Label}:** {Words(row)}" + (row.Part.Overlap ? Speech.Text("minutes.speaking-at-once") : ""))));
        return string.Join(Environment.NewLine, text);
    }

    private static string Tail(MinuteItem item) =>
        (item.Kind == "question" ? item.Answer == null ? Speech.Text("minutes.no-answer-after") : $" — {item.Answer.Text}" : "") +
        (item.Owner == null ? "" : $" — {item.Owner.Label}") + (item.Due == null ? "" : Speech.Text("minutes.due-named", item.Due)) +
        (item.Cancelled == null ? "" : Speech.Text("minutes.cancelled"));
}
