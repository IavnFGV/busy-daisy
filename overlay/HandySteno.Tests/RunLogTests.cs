using System.Net;
using System.Text.Json;
using BusyGarden.Support;
using HandySteno.Client;
using Xunit;

/// <summary>The journal has to tell enough to repeat a failure and nothing about the user (#279).</summary>
public sealed class RunLogTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("run-log-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    private RunLog Log(bool demo = false) => new(new Journal(new AppInfo("sample", "owner/sample", "Sample", folder, new BuildVersion(0, 2, 0, 5), null)), demo);

    private List<JsonElement> Lines(string? operation = null) => File.Exists(Path.Combine(folder, "events.jsonl"))
        ? [.. File.ReadAllLines(Path.Combine(folder, "events.jsonl")).Select(line => JsonDocument.Parse(line).RootElement).Where(line => operation == null || line.GetProperty("operation").GetString() == operation)] : [];

    private static string? Field(JsonElement line, string name) => line.GetProperty("attributes").TryGetProperty(name, out var value) ? value.ToString() : null;

    [Fact]
    public void OneRunHasOneNumberAndTheFirstReasonOfTheEndWins()
    {
        var log = Log();
        log.Start("updated", "update");
        log.Ready();
        log.Leaving("update");
        log.Leaving("windows");
        log.Exit();
        log.Exit();
        Assert.Equal(["start", "ready", "exit"], Lines().Select(line => line.GetProperty("operation").GetString()));
        Assert.Single(Lines().Select(line => Field(line, "run")).Distinct());
        Assert.Equal("updated", Field(Lines()[0], "mode"));
        Assert.Equal("update", Field(Lines()[2], "why"));
        Assert.Null(Field(Lines()[0], "demo"));
    }

    [Fact]
    public void LinesOfTheDemoAreMarkedAndLieAmongTheRealOnes()
    {
        Log().Start("usual", "person");
        Log(demo: true).Start("demo", "person");
        Assert.Equal([null, "True"], Lines("start").Select(line => Field(line, "demo")));
    }

    [Fact]
    public void TheSameChoicesAreWrittenOnce()
    {
        var log = Log();
        foreach (var theme in new[] { "light", "light", "dark" }) log.State("window", ("theme", theme));
        log.State("core", ("theme", "dark"));
        Assert.Equal(["light", "dark", "dark"], Lines("state").Select(line => Field(line, "theme")));
    }

    [Fact]
    public void RepeatedWorkIsWrittenWhenItEndsInAnotherWayOrTakesMuchLonger()
    {
        var log = Log();
        log.Work("minutes_request", "gemini", "ok", 900);
        log.Work("minutes_request", "gemini", "ok", 1200);
        log.Work("minutes_request", "gemini", "ok", 9000);
        log.Work("minutes_request", "gemini", "limit", 100, failed: true);
        log.Work("minutes_request", "ollama", "ok", 100);
        Assert.Equal(["900", "9000", "100", "100"], Lines().Select(line => Field(line, "ms")));
        Assert.Equal("limit", Lines()[2].GetProperty("error").GetProperty("type").GetString());
    }

    private sealed class Answer(HttpStatusCode code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent("[]") });
    }

    [Theory]
    [InlineData(null, "200", UpdateState.NoReleases)]
    [InlineData("503", "503", UpdateState.Failed)]
    [InlineData("Timeout", "Timeout", UpdateState.Failed)]
    [InlineData("NameResolutionError", "HttpRequestException", UpdateState.Failed)]
    public async Task TheCheckOfUpdatesIsToldAndCanBeInvented(string? invented, string outcome, UpdateState state)
    {
        var app = new AppInfo("sample", "owner/sample", "Sample", folder, new BuildVersion(0, 2, 0, 5), null);
        var checker = new UpdateChecker(app, new Told(Log(), "update_check", invented == null ? null : (invented, 30, null), new Answer(HttpStatusCode.OK)));
        await checker.CheckAsync();
        Assert.Equal(state, checker.State);
        var line = Assert.Single(Lines("update_check"));
        Assert.Equal(outcome, Field(line, "outcome"));
        Assert.True(invented == null || long.Parse(Field(line, "ms")!) >= 25);
    }

    [Fact]
    public void AStandAnswersOnlyForThoseItNames()
    {
        const string stand = """{"github":{"ms":3000,"outcome":503},"gemini":{"answer":{"topics":[]}}}""";
        Assert.Equal(("503", 3000, null), Bench.Read(stand, "github"));
        Assert.Equal((null, 0, """{"topics":[]}"""), Bench.Read(stand, "gemini"));
        Assert.Null(Bench.Read(stand, "ollama"));
    }

    [Fact]
    public void OnlyACopyWithItsOwnDataHasALockOfItsOwn()
    {
        Assert.Equal("", Bench.SuffixOf(null));
        Assert.Equal(Bench.SuffixOf(@"D:\Check"), Bench.SuffixOf(@"d:\check\"));
        Assert.NotEqual(Bench.SuffixOf(@"D:\check"), Bench.SuffixOf(@"D:\other"));
    }
}
