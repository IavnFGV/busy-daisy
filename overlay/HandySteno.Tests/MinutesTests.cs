using System.Text.Json;
using System.Threading.Channels;
using AppSupport;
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
    public void SaysWhereTheTextGoes(string state, string place, string expected) =>
        Assert.Equal(expected, MinutesText.Route(In(state, place), "Gemini"));

    [Fact]
    public void DescribesTheStateAndTheCost()
    {
        Assert.Equal("Не ведётся", MinutesText.State(null));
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
}
