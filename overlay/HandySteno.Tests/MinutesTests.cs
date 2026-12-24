using System.Text.Json;
using System.Threading.Channels;
using BusyGarden.Support;
using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class MinutesTests
{
    internal sealed class Core : ICoreChannel
    {
        private readonly Channel<string> lines = Channel.CreateUnbounded<string>();
        public List<JsonElement> Sent { get; } = [];

        public void Say(string line) => lines.Writer.TryWrite(line);
        public void End() => lines.Writer.Complete();
        public IAsyncEnumerable<string> ReadAsync() => lines.Reader.ReadAllAsync();

        public Task SendAsync(string line)
        {
            var request = JsonDocument.Parse(line).RootElement.Clone();
            Sent.Add(request);
            Say($$"""{"type":"reply","id":{{request.GetProperty("id")}},"ok":true,"changed":true}""");
            return Task.CompletedTask;
        }

        public Task<EventError?> FailureAsync() => Task.FromResult<EventError?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private const string Status = """
        {"state":"waiting","provider":"gemini","model":"m","place":"cloud","address":"a","waiting":1,"held":2,"complete":false,
         "error":null,"retry_s":null,"updated_s":75,"usage":{"requests":3,"tokens_in":10,"tokens_out":2,"cost_usd":0.034}}
        """;

    private static MinuteItem Item(string id, string kind, string text, string? answer = null) =>
        new(id, kind, text, 1, 0, 1, "Вера", null, null, answer == null ? null : new(answer), null);

    private static MinutesStatus In(string state, string place = "cloud", int? updated = null) =>
        new(state, "gemini", "m", place, 0, 0, false, null, null, updated, new(0, 0));

    [Fact]
    public async Task ReadsMinutesAndForgetsThemWithTheNextCall()
    {
        var core = new Core();
        var client = new CallClient(core);
        core.Say("""{"type":"minutes_models","minutes_models":[{"id":"gemini","name":"Gemini","place":"cloud","address":"a","model":"m","key":"none"}]}""");
        core.Say($$$"""
            {"type":"session","session":{"minutes":{{{Status}}},"minutes_items":[{"id":"A1","kind":"action","text":"Позвонить","utterance":4,"offset":3,
             "speaker":2,"label":"Вера","owner":{"speaker":null,"label":"Олег"},"due":"завтра","answer":null,"cancelled":null,"edited":["due"]}]}}
            """.ReplaceLineEndings(""));
        core.End();
        await client.RunAsync();
        Assert.Null(client.Broken);
        Assert.True(client.MinutesModels[0] is { Cloud: true, Ready: false });
        Assert.True(client.Minutes is { On: true, Cloud: true, Held: 2, UpdatedS: 75 });
        Assert.Equal(("Олег", "завтра"), (client.MinuteItems[0].Owner!.Label, client.MinuteItems[0].Due));

        core = new Core();
        client = new CallClient(core);
        core.Say($$$"""{"type":"session","session":{"minutes":{{{Status.ReplaceLineEndings("")}}} }}""");
        core.Say("""{"type":"session","session":{"minutes":null,"minutes_items":[]}}""");
        core.End();
        await client.RunAsync();
        Assert.Null(client.Minutes);
        Assert.Empty(client.MinuteItems);
    }

    [Fact]
    public async Task SendsConsentOnlyWhenItIsGiven()
    {
        var core = new Core();
        var client = new CallClient(core);
        var reading = client.RunAsync();
        await client.StartAsync("a", null);
        await client.StartAsync("a", null, new("gemini", Consent: true));
        await client.StartMinutesAsync(new("ollama", Consent: false), earlier: true);
        await client.EditMinutesAsync("A1", new Dictionary<string, object?> { ["due"] = null });
        core.End();
        await reading;
        var args = core.Sent.Select(request => request.GetProperty("args")).ToList();
        Assert.Equal(JsonValueKind.Null, args[0].GetProperty("minutes").ValueKind);
        Assert.True(args[1].GetProperty("minutes").GetProperty("consent").GetBoolean());
        Assert.Equal("gemini", args[1].GetProperty("minutes").GetProperty("provider").GetString());
        Assert.False(args[2].GetProperty("consent").GetBoolean());
        Assert.True(args[2].GetProperty("earlier").GetBoolean());
        Assert.Equal((2, "A1"), (args[3].EnumerateObject().Count(), args[3].GetProperty("item").GetString()));
    }

    [Theory]
    [InlineData("waiting", "cloud", "Текст уходит в Gemini")]
    [InlineData("updating", "cloud", "Текст уходит в Gemini")]
    [InlineData("finishing", "cloud", "Текст уходит в Gemini")]
    [InlineData("paused", "cloud", "Сейчас текст не уходит")]
    [InlineData("failed", "cloud", "Сейчас текст не уходит")]
    [InlineData("done", "cloud", "Текст звонка отправлен в Gemini")]
    [InlineData("updating", "local", "Текст остаётся на этом компьютере")]
    [InlineData("waiting", "network", "Текст уходит в Gemini")]
    public void SaysWhereTheTextGoes(string state, string place, string expected) =>
        Assert.Equal(expected, MinutesText.Route(In(state, place), "Gemini"));

    private static MinutesModel Own(string place, string address) => new("own", "Свой сервер", place, address, "m", "optional", []);

    [Fact]
    public void OwnServerIsNeverCalledThisComputerWhenItIsNot()
    {
        Assert.True(Own("network", "http://10.0.0.1/v1") is { Cloud: true, Ready: true });
        Assert.False(Own("local", "http://localhost/v1").Cloud);
        Assert.False(Own("cloud", "").Ready);
        Assert.Equal("Сначала нужен адрес", MinutesText.Place(Own("cloud", "")));
        Assert.Equal("Текст уйдёт на http://10.0.0.1/v1", MinutesText.Place(Own("network", "http://10.0.0.1/v1")));
        Assert.Contains("уходит с этого компьютера", MinutesText.About(Own("network", "http://10.0.0.1/v1")));
        Assert.Contains("программа не знает", MinutesText.About(Own("local", "http://localhost/v1")));
        Assert.Equal("Текст уходит на ваш сервер", MinutesText.Route(In("waiting", "network") with { Provider = "own" }, "Свой сервер"));
        Assert.Equal("Текст получает ваш сервер на этом компьютере", MinutesText.Route(In("waiting", "local") with { Provider = "own" }, ""));
    }

    [Fact]
    public void KeyWaitsUntilTheAddressIsSaved()
    {
        var own = Own("network", "http://10.0.0.1/v1");
        Assert.Contains("Сначала сохраните сервер", MinutesText.KeyWaits(own, "http://10.0.0.2/v1"));
        Assert.Equal("", MinutesText.KeyWaits(own, " http://10.0.0.1/v1 "));
        Assert.Equal("", MinutesText.KeyWaits(own with { Id = "claude" }, ""));
    }

    [Fact]
    public void ConsentBeforeACallSaysWhereTheTextGoes()
    {
        var gemini = new MinutesModel("gemini", "Gemini", "cloud", "google", "m", "saved");
        Assert.Equal("Разрешаю отправлять текст этого звонка в Gemini", MinutesText.Consent(gemini));
        Assert.Equal("Разрешаю отправлять текст этого звонка на ваш сервер http://10.0.0.1/v1", MinutesText.Consent(Own("network", "http://10.0.0.1/v1")));
        Assert.Equal("Текст получит ваш сервер на этом компьютере.", MinutesText.Stays(Own("local", "http://localhost/v1")));
        Assert.Contains("основные моменты", MinutesText.Stays(new("ollama", "Ollama", "local", "localhost", "m", null)));
    }

    [Fact]
    public async Task ConsentNamesTheAddressAndChoicesReachTheCore()
    {
        var core = new Core();
        var client = new CallClient(core);
        core.Say("""{"type":"minutes_models","minutes_models":[{"id":"own","name":"Свой сервер","place":"network","address":"http://10.0.0.1/v1","model":"m","models":[],"key":"optional","check":{"state":"ok","message":null,"seconds":1.25}}]}""");
        core.Say("""{"type":"minutes_options","minutes_options":{"every_s":300,"detail":"full","limit_usd":5,"spent_usd":0.5,"unpriced":2}}""");
        var reading = client.RunAsync();
        await client.CheckModelAsync("own");
        var shown = Own("network", "http://10.0.0.1/v1");
        await client.StartAsync("a", null, MinutesRequest.For(shown));
        await client.StartMinutesAsync(MinutesRequest.For(shown with { Address = "http://10.0.0.9/v1", Place = "cloud" }), earlier: false);
        await client.TuneMinutesAsync(everyS: 60);
        await client.LimitSpendingAsync(null);
        await client.SetModelAsync("own", "m", "http://10.0.0.2/v1");
        await client.SetModelKeyAsync("own", "invented-key", paid: false, remember: false, "http://10.0.0.1/v1");
        core.End();
        await reading;
        Assert.Null(client.Broken);
        Assert.Equal("Отвечает, 1,3 с.", MinutesText.Check(client.MinutesModels[0].Check));
        Assert.True(client.MinutesOptions is { EveryS: 300, Detail: "full", LimitUsd: 5, SpentUsd: 0.5, Unpriced: 2 });
        var args = core.Sent.Select(request => request.GetProperty("args")).ToList();
        Assert.Equal(["check_model", "start", "start_minutes", "tune_minutes", "limit_spending", "set_model", "set_model_key"],
            core.Sent.Select(request => request.GetProperty("command").GetString()));
        string[] Seen(JsonElement sent) => [.. new[] { "address", "model", "place" }.Select(name => sent.GetProperty(name).GetString()!)];
        Assert.Equal(["http://10.0.0.1/v1", "m", "network"], Seen(args[1].GetProperty("minutes")));
        Assert.Equal(["http://10.0.0.9/v1", "m", "cloud"], Seen(args[2]));
        Assert.True(args[2].GetProperty("consent").GetBoolean());
        Assert.False(MinutesRequest.For(Own("local", "http://localhost/v1")).Consent);
        Assert.Equal((60, JsonValueKind.Null), (args[3].GetProperty("every_s").GetInt32(), args[3].GetProperty("detail").ValueKind));
        Assert.Equal(JsonValueKind.Null, args[4].GetProperty("usd").ValueKind);
        Assert.Equal("http://10.0.0.2/v1", args[5].GetProperty("address").GetString());
        Assert.Equal("http://10.0.0.1/v1", args[6].GetProperty("address").GetString());
    }

    [Fact]
    public void MoneyOfTheMonthIsHonest()
    {
        Assert.Equal("За этот месяц: 0,00 $, потолка нет.", MinutesText.Month(new(120, "usual", null, 0, 0)));
        Assert.Equal("За этот месяц: около 1,25 $ из 5,00 $.", MinutesText.Month(new(120, "usual", 5, 1.25, 0)));
        Assert.Contains("2 запроса с неизвестной ценой", MinutesText.Month(new(120, "usual", null, 1, 2)));
        Assert.Contains("не читается", MinutesText.Month(new(120, "usual", null, null, 0)));
        Assert.Equal("За звонок: 1 запрос, цена неизвестна.", MinutesText.Usage(new(1, null)));
        Assert.Equal([2.5, 2.5, 5, null, null, null, null],
            new[] { "2,5", " 2.5 $", "5", "", "0", "-1", "много" }.Select(MinutesText.Limit));
    }

    [Fact]
    public void DescribesTheStateAndTheCost()
    {
        Assert.Equal("Не ведётся", MinutesText.State(null));
        Assert.Equal("Составит после звонка", MinutesText.State(In("later")));
        Assert.Equal("За звонок: 1 запрос, из лимита Codex.", MinutesText.Usage(new(1, 0), subscription: true));
        var codex = new MinutesModel("codex", "Codex", "cloud", "chatgpt.com", "gpt-6.2-sol", null);
        Assert.True(codex.Ready);
        Assert.Contains("конфиденциальное", MinutesText.Warning(codex));
        Assert.Contains("Data Controls", MinutesText.About(codex));
        Assert.Equal("Codex не установлен", MinutesText.Place(codex with { Address = "" }));
        Assert.Equal("Ждёт текста", MinutesText.State(In("waiting")));
        Assert.Equal("Обновлён на 1:15", MinutesText.State(In("waiting", updated: 75)));
        Assert.StartsWith("За звонок: 3 запроса, около 0", MinutesText.Usage(new(3, 0.034)));
        Assert.Equal("За звонок: 11 запросов, бесплатно.", MinutesText.Usage(new(11, 0)));
        Assert.StartsWith("21 реплика не отправлена", MinutesText.Held(21));
    }

    [Fact]
    public void OpenQuestionsComeFirstAndOnlyThePresentTopicIsShownDuringTheCall()
    {
        MinuteItem[] items = [Item("T1", "topic", "Стенд"), Item("Q1", "question", "Когда?", "В четверг"), Item("Q2", "question", "Кто?"), Item("T2", "topic", "Каталоги")];
        var live = MinutesText.Sections(items, live: true).ToList();
        Assert.Equal(["T2"], live[0].Items.Select(item => item.Id));
        Assert.Equal(["Сейчас обсуждают", "Ждут ответа", "Вопросы с ответом"], live.Select(section => section.Title));
        Assert.Equal(["Q2", "Q1"], live.Skip(1).SelectMany(section => section.Items).Select(item => item.Id));
        Assert.Equal(["T1", "T2"], MinutesText.Sections(items, live: false).First().Items.Select(item => item.Id));
        Assert.Contains("- Когда? — В четверг", MinutesText.Copy(items));
        Assert.Contains("- Кто? — ответа нет", MinutesText.Copy(items));
    }

    [Fact]
    public void MinutesFollowTheConversationWithTasksRepeatedAtTheEnd()
    {
        MinuteItem[] items = [Item("P1", "point", "Начали"), Item("T1", "topic", "Стенд") with { Summary = "О стенде." }, Item("A1", "action", "Встретить"),
            Item("A2", "action", "Не надо") with { Cancelled = new(3) }, Item("T2", "topic", "Каталоги"), Item("Q1", "question", "Когда?", "В четверг")];
        var flow = MinutesText.Flow(items);
        Assert.Equal([null, "T1", "T2"], flow.Select(part => part.Topic?.Id));
        Assert.Equal(["P1", "A1", "A2", "Q1"], flow.SelectMany(part => part.Items).Select(item => item.Id));
        Assert.Equal(["A1"], MinutesText.Tasks(items).Select(item => item.Id));
        var text = MinutesText.Copy(items, flow: true).ReplaceLineEndings("\n");
        Assert.Contains("Стенд\nО стенде.\n- Поручение: Встретить", text);
        Assert.Contains("Каталоги\n- Вопрос: Когда? — В четверг", text);
        Assert.Contains("Кто что делает\n- Встретить", text);
        Assert.Empty(MinutesText.Flow([Item("Q1", "question", "Когда?")]));
    }
}
