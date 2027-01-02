using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using BusyGarden.Support;
using HandySteno.Client;
using Xunit;

public sealed class SupportTests : IDisposable
{
    private const string Key = "secret-upload-key";
    private readonly string folder = Directory.CreateTempSubdirectory("app-support-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (request.Content != null) await request.Content.LoadIntoBufferAsync();
            return answer(request);
        }
    }

    private AppInfo App(int build = 5) => new("sample", "owner/sample", "Sample", folder, new BuildVersion(0, 2, 0, build), null);

    private string Settings(string url = "https://hub.example/v1/reports")
    {
        var path = Path.Combine(folder, "report-hub.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { url, token = Key }));
        return path;
    }

    private static string Release(string tag, bool draft = false, string? asset = null) => JsonSerializer.Serialize(new
    {
        draft, prerelease = false, tag_name = tag, body = "Что нового", published_at = "2026-12-15T10:00:00Z",
        html_url = "https://evil.example/", assets = new[] { new { name = asset ?? $"Sample-{tag[1..]}-win-x64-setup.exe", state = "uploaded" } },
    });

    private async Task<UpdateChecker> Check(HttpStatusCode code, string body, int build = 5)
    {
        var checker = new UpdateChecker(App(build), new Fake(_ => new(code) { Content = new StringContent(body) }));
        await checker.CheckAsync();
        return checker;
    }

    [Fact]
    public async Task NewestReleaseIsChosenByNumberAndLinksAreOurOwn()
    {
        var body = $"[{Release("v0.2.0-build.0009")},{Release("v0.2.0-build.0010")},{Release("v9.0.0-build.0001", draft: true)}," +
                   $"{Release("v8.0.0-build.0001", asset: "other.zip")},{Release("nightly")}]";
        var checker = await Check(HttpStatusCode.OK, body);
        Assert.Equal(UpdateState.Available, checker.State);
        Assert.Equal("v0.2.0-build.0010", checker.Newest!.Version.Tag);
        Assert.Equal("https://github.com/owner/sample/releases/download/v0.2.0-build.0010/Sample-0.2.0-build.0010-win-x64-setup.exe",
            checker.Newest.Download.ToString());
        Assert.Equal(UpdateState.Latest, (await Check(HttpStatusCode.OK, body, build: 10)).State);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}", UpdateState.NoReleases)]
    [InlineData(HttpStatusCode.OK, "[]", UpdateState.NoReleases)]
    [InlineData(HttpStatusCode.Forbidden, "{}", UpdateState.Failed)]
    [InlineData(HttpStatusCode.OK, "<html>", UpdateState.Failed)]
    [InlineData(HttpStatusCode.OK, "{}", UpdateState.Failed)]
    [InlineData(HttpStatusCode.OK, "[{}]", UpdateState.NoReleases)]
    public async Task BadAnswersBecomeStates(HttpStatusCode code, string body, UpdateState expected) =>
        Assert.Equal(expected, (await Check(code, body)).State);

    [Fact]
    public async Task ReportHoldsOnlyWhatWasPromisedAndTheKeyStaysInTheHeader()
    {
        var journal = new Journal(App());
        journal.Add(new JournalEvent("a", "failed", "speech", new EventError("ValueError", "плохо", "Traceback")));
        HttpRequestMessage? sent = null;
        byte[]? body = null;
        var feedback = new Feedback(App() with { ReportSettings = Settings() }, journal, new Fake(request =>
        {
            (sent, body) = (request, request.Content!.ReadAsByteArrayAsync().Result);
            return new(HttpStatusCode.Created);
        }));
        var report = feedback.Build(true, "  Не работает  ", " ");
        await feedback.SendAsync(report);
        Assert.Equal($"Bearer {Key}", sent!.Headers.Authorization!.ToString());
        Assert.NotNull(sent.Content!.Headers.ContentLength);
        Assert.True(body.AsSpan().IndexOf(report) > 0);
        using var zip = new ZipArchive(new MemoryStream(report));
        Assert.Equal(["report-hub/envelope.json", "report-hub/events.jsonl"], zip.Entries.Select(entry => entry.FullName));
        var texts = zip.Entries.Select(entry => new StreamReader(entry.Open(), Encoding.UTF8).ReadToEnd()).ToList();
        Assert.DoesNotContain(texts, text => text.Contains(Key));
        var envelope = JsonDocument.Parse(texts[0]).RootElement;
        Assert.Equal("Не работает", envelope.GetProperty("description").GetString());
        Assert.Equal("v0.2.0-build.0005", envelope.GetProperty("source").GetProperty("ref").GetString());
        Assert.False(envelope.TryGetProperty("contact", out _));
        Assert.Equal("ValueError", JsonDocument.Parse(texts[1].Split('\n')[0]).RootElement.GetProperty("error").GetProperty("type").GetString());
        var again = JsonDocument.Parse(new StreamReader(new ZipArchive(new MemoryStream(feedback.Build(false, "x", null)))
            .Entries[0].Open()).ReadToEnd()).RootElement;
        Assert.Equal(envelope.GetProperty("installation_id").GetString(), again.GetProperty("installation_id").GetString());
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1], Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 2],
        WebP = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, 3];

    [Fact]
    public void PicturesKeepTheirOrderAndNeedNoText()
    {
        var report = new Feedback(App() with { ReportSettings = Settings() }, new Journal(App())).Build(true, "", null, [Jpeg, Png, WebP]);
        using var zip = new ZipArchive(new MemoryStream(report));
        Assert.Equal(["report-hub/screenshots/01.jpg", "report-hub/screenshots/02.png", "report-hub/screenshots/03.webp"],
            zip.Entries.Skip(2).Select(entry => entry.FullName));
        using var stored = new MemoryStream();
        using (var second = zip.Entries[3].Open()) second.CopyTo(stored);
        Assert.Equal(Png, stored.ToArray());
        Assert.Equal("", JsonDocument.Parse(new StreamReader(zip.Entries[0].Open()).ReadToEnd()).RootElement.GetProperty("description").GetString());
        Assert.Contains("report-hub/screenshots/02.png\n(картинка, 1 КБ)", Feedback.Describe(report));
    }

    [Fact]
    public void PicturesTheHubWouldSkipAreRefused()
    {
        var feedback = new Feedback(App() with { ReportSettings = Settings() }, new Journal(App()));
        Assert.Throws<ArgumentException>(() => feedback.Build(true, "x", null, [.. Enumerable.Repeat(Png, Feedback.MaxPictures + 1)]));
        Assert.Throws<ArgumentException>(() => feedback.Build(true, "x", null, [[.. Png, .. new byte[Feedback.MaxPicture]]]));
        Assert.Throws<ArgumentException>(() => feedback.Build(true, "x", null, ["GIF89a"u8.ToArray()]));
        byte[] large = [.. Png, .. new byte[Feedback.MaxPicture - Png.Length]];
        Assert.False(Feedback.TooLarge(feedback.Build(true, "x", null, [large, large, large])));
        Assert.True(Feedback.TooLarge(feedback.Build(true, "x", null, [large, large, large, large])));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.Unauthorized, "ключ")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "большой")]
    [InlineData(HttpStatusCode.TooManyRequests, "позже")]
    [InlineData(HttpStatusCode.BadGateway, "502")]
    [InlineData(HttpStatusCode.Found, "302")]
    public async Task AnswersOfTheHubAreExplained(HttpStatusCode code, string? expected)
    {
        var feedback = new Feedback(App() with { ReportSettings = Settings() }, new Journal(App()), new Fake(_ => new(code)));
        var error = await Record.ExceptionAsync(() => feedback.SendAsync([1]));
        if (expected == null) Assert.Null(error);
        else Assert.Contains(expected, Assert.IsType<SendException>(error).Message);
    }

    [Fact]
    public void WithoutASafeAddressTheReportCanOnlyBeSaved()
    {
        Assert.False(new Feedback(App() with { ReportSettings = null }, new Journal(App())).CanSend);
        Assert.False(new Feedback(App() with { ReportSettings = Settings("http://hub.example/v1/reports") }, new Journal(App())).CanSend);
        Assert.True(new Feedback(App() with { ReportSettings = Settings() }, new Journal(App())).CanSend);
        Assert.True(new Feedback(App() with { ReportSettings = Settings("http://127.0.0.1:8000/v1/reports") }, new Journal(App())).CanSend);
        File.WriteAllText(Path.Combine(folder, "report-hub.json"), "{\"url\": null}");
        Assert.False(new Feedback(App() with { ReportSettings = Path.Combine(folder, "report-hub.json") }, new Journal(App())).CanSend);
    }

    [Fact]
    public void JournalIsShortAndHandBuildsHaveNoNumber()
    {
        var journal = new Journal(App(build: 0));
        for (var i = 0; i < 510; i++) journal.Add(new JournalEvent($"{i}", "succeeded", "call"));
        var lines = journal.Read().Trim().Split('\n');
        Assert.Equal(500, lines.Length);
        Assert.DoesNotContain("\"build\"", lines[^1]);
        Assert.Equal("509", JsonDocument.Parse(lines[^1]).RootElement.GetProperty("id").GetString());
    }
}

public sealed class CallSupportTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("call-support-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    private sealed class Script(EventError? failure, params string[] lines) : HandySteno.Client.ICoreChannel
    {
        public async IAsyncEnumerable<string> ReadAsync()
        {
            foreach (var line in lines) { await Task.Yield(); yield return line; }
        }
        public Task SendAsync(string line) => Task.CompletedTask;
        public Task<EventError?> FailureAsync() => Task.FromResult(failure);
        public ValueTask DisposeAsync() => default;
    }

    private static string Notices(string code, string message) => JsonSerializer.Serialize(
        new { type = "notices", notices = new[] { new { code, level = "error", message } } });

    /// <summary>What has happened to the call, without the lines about the run itself.</summary>
    private Task<List<JsonElement>> Events(EventError? failure, params string[] lines) => Events(failure, false, lines);

    private async Task<List<JsonElement>> Events(EventError? failure, bool all, params string[] lines)
    {
        var support = new HandySteno.Client.CallSupport(typeof(CallSupportTests).Assembly, folder, null);
        var channel = new Script(failure, lines);
        var client = new HandySteno.Client.CallClient(channel);
        support.Watch(client);
        await client.RunAsync();
        await support.CoreEndedAsync(channel);
        var file = Path.Combine(folder, "events.jsonl");
        return File.Exists(file) ? File.ReadAllLines(file).Select(line => JsonDocument.Parse(line).RootElement)
            .Where(item => all || item.GetProperty("operation").GetString() is not ("core_ready" or "state" or "call_phase" or "call_stage")).ToList() : [];
    }

    [Fact]
    public void TracebackKeepsPlacesAndDropsWords()
    {
        var error = PythonError.Find([
            "noise", "Exception in thread asr:", "Traceback (most recent call last):",
            "  File \"D:\\Users\\Ann\\call\\session.py\", line 12, in run", "    say('секрет')",
            "  File \"C:\\py\\Lib\\site-packages\\scipy\\linalg.py\", line 3, in solve",
            "  File \"C:\\Users\\Ann\\other.py\", line 4, in <module>",
            "ValueError: нельзя разобрать секрет", "tail"], "D:\\Users\\Ann\\call", "handy-steno")!;
        Assert.Equal("ValueError", error.Type);
        Assert.Null(error.Message);
        Assert.Contains("\"handy-steno/session.py\", line 12, in run", error.Traceback);
        Assert.Contains("\"site-packages/scipy/linalg.py\"", error.Traceback);
        Assert.DoesNotContain("секрет", error.Traceback);
        Assert.DoesNotContain("Ann", error.Traceback);
        Assert.Null(PythonError.Find(["просто текст"], "D:\\", "handy-steno"));
    }

    [Fact]
    public async Task GoodCallIsOneSuccessAndHoldsNoCallData()
    {
        var events = await Events(null,
            """{"type":"session","session":{"phase":"live","folder":"D:\\secret"}}""",
            Notices("device_mic", "Я: секретный микрофон отключён"),
            """{"type":"session","session":{"phase":"done"}}""", """{"type":"session","session":{"elapsed_s":5}}""");
        var only = Assert.Single(events);
        Assert.Equal("succeeded", only.GetProperty("status").GetString());
        Assert.DoesNotContain("secret", only.GetRawText());
    }

    [Fact]
    public async Task MicrophoneEventsAndFutureFieldsAreIncludedInTheReport()
    {
        var events = await Events(null,
            """{"type":"microphone_log","event":"chosen","details":{"vid":"047f","product":"Blackwire 3220"}}""",
            """{"type":"microphone_log","event":"future","details":{"extra":{"value":true}},"added":42}""");
        Assert.Equal(2, events.Count);
        Assert.All(events, item => Assert.Equal("microphone", item.GetProperty("operation").GetString()));
        Assert.Equal("047f", events[0].GetProperty("attributes").GetProperty("vid").GetString());
        var future = events[1].GetProperty("attributes");
        Assert.Equal("future", future.GetProperty("event").GetString());
        Assert.True(future.GetProperty("extra").GetProperty("value").GetBoolean());
        var support = new HandySteno.Client.CallSupport(typeof(CallSupportTests).Assembly, folder, null);
        Assert.Contains("Blackwire 3220", Feedback.Describe(support.Feedback.Build(true, "Кнопка", null)));
    }

    [Fact]
    public async Task MessageTheCoreCouldNotWriteLeavesOnlyTheKindOfTheError()
    {
        var only = Assert.Single(await Events(null,
            """{"type":"outside_log","operation":"core_output","who":"reply","outcome":"UnicodeEncodeError","ms":0,"size":null,"text":"secret"}"""));
        Assert.Equal(("failed", "core_output"), (only.GetProperty("status").GetString(), only.GetProperty("operation").GetString()));
        Assert.Equal("UnicodeEncodeError", only.GetProperty("error").GetProperty("type").GetString());
        Assert.Equal("reply", only.GetProperty("attributes").GetProperty("who").GetString());
        Assert.DoesNotContain("secret", only.GetRawText());
    }

    [Fact]
    public async Task CallWithASilentTrackIsNotASuccess()
    {
        const string done = """{"type":"session","session":{"phase":"done"}}""";
        const string live = """{"type":"session","session":{"phase":"live"}}""";
        const string why = "Причина: устройство звука недоступно, код -9999 (OSError)";
        var only = Assert.Single(await Events(null, live, Notices("source_system", $"Собеседники: подключаюсь снова. {why}"),
            Notices("source_system", $"Собеседники: дорожка пустая. {why}"), done));
        Assert.Equal("sound", only.GetProperty("operation").GetString());
        Assert.Equal("OSError", only.GetProperty("error").GetProperty("type").GetString());
        Assert.Contains("-9999", only.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task SoundThatCameBackLeavesAReasonAndASuccess()
    {
        var events = await Events(null, """{"type":"session","session":{"phase":"live"}}""",
            Notices("source_mic", "Я: подключаюсь снова. Причина: устройство звука недоступно (OSError)"),
            """{"type":"notices","notices":[]}""", """{"type":"session","session":{"phase":"done"}}""");
        Assert.Equal(["sound", "call"], events.Select(item => item.GetProperty("operation").GetString()));
    }

    [Fact]
    public async Task FaultsAreWrittenOnceWithoutFreeText()
    {
        var notice = Notices("processing", "Я: сбой распознавания (ValueError)");
        var events = await Events(new EventError("CoreExit", "exit code 1", null), notice, notice,
            Notices("processing", "Я: запись дорожки остановлена ([Errno 5] C:/Users/Ann)"),
            """{"type":"session","session":{"phase":"done"}}""");
        Assert.Equal(3, events.Count);
        Assert.All(events, item => Assert.Equal("failed", item.GetProperty("status").GetString()));
        Assert.Equal("ValueError", events[0].GetProperty("error").GetProperty("type").GetString());
        Assert.DoesNotContain("Ann", events[1].GetRawText());
        Assert.Equal("core", events[2].GetProperty("operation").GetString());
    }

    [Fact]
    public async Task ASilentModelIsAFailedCallAndNotASuccess()
    {
        var events = await Events(null, Notices("text_lost", "Модель распознавания перестала отвечать. Текста до конца звонка не будет, звук записывается."),
            """{"type":"session","session":{"phase":"done"}}""");
        var only = Assert.Single(events);
        Assert.Equal(("call", "failed"), (only.GetProperty("operation").GetString(), only.GetProperty("status").GetString()));
        Assert.Equal("text_lost", only.GetProperty("error").GetProperty("type").GetString());
    }

    [Fact]
    public async Task AModelThatAnsweredLateIsNotAFailure()
    {
        var late = Notices("text_late", "Модель распознавания пока не отвечает. Ждём её, звук записывается.").Replace("\"error\"", "\"info\"");
        var events = await Events(null, late, """{"type":"notices","notices":[]}""", """{"type":"session","session":{"phase":"done"}}""");
        Assert.Equal("succeeded", Assert.Single(events).GetProperty("status").GetString());
    }

    [Fact]
    public async Task BrokenMessageIsJournaledAndTheRestIsStillRead()
    {
        var events = await Events(null, "{}", "not json", """{"type":"session","session":{"phase":"done"}}""");
        var only = Assert.Single(events);
        Assert.Equal("channel", only.GetProperty("operation").GetString());
    }

    [Fact]
    public void TextThatLooksLikeATracebackDoesNotGetThrough()
    {
        var error = PythonError.Find(["Traceback (most recent call last):",
            "  File \"секретные слова\", line 1, in run", "  File \"a.py\", line 1, in тайна про Ann", "Секрет: x", "Secret: x"], "D:\\", "handy-steno")!;
        Assert.Equal("UnknownError", error.Type);
        Assert.DoesNotContain("секрет", error.Traceback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Secret", error.Traceback);
        Assert.DoesNotContain("Ann", error.Traceback);
    }

    [Fact]
    public async Task OneStrangeReleaseAndATornJournalLineDoNoHarm()
    {
        var app = new AppInfo("sample", "o/s", "Sample", folder, new BuildVersion(0, 1, 0, 1), null);
        string Entry(string tag) => $$"""{"draft":false,"prerelease":false,"tag_name":"{{tag}}","body":null,"published_at":null,"assets":[{"name":"Sample-{{tag[1..]}}-win-x64-setup.exe","state":"uploaded"}]}""";
        var checker = new UpdateChecker(app, new Answer($"[{{}},{Entry("v0.3.0-build.00009")},{Entry("v0.2.0-build.0002")}]"));
        await checker.CheckAsync();
        Assert.Equal("v0.2.0-build.0002", checker.Newest!.Version.Tag);
        Assert.Null(checker.Newest.Published);
        File.WriteAllText(Path.Combine(folder, "events.jsonl"), "{\"id\":\"a\"}\n{\"id\":\"to");
        Assert.Equal("{\"id\":\"a\"}\n", new Journal(app).Read());
    }

    private sealed class Answer(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
