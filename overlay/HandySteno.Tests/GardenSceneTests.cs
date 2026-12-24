using System.Text.Json;
using HandySteno.Client;
using HandySteno.Motion;
using Xunit;

namespace HandySteno.Tests;

public sealed class GardenSceneTests
{
    private static HeroFrame Hero(GardenScene scene, string code) => scene.Heroes.Single(h => h.Code == code);
    private static string Tractor(GardenScene scene) => Hero(scene, "TR").State;
    private static string Home(GardenScene scene) => Hero(scene, "HM").State;

    private sealed class Stream(GardenScene scene, double duration = 100)
    {
        private readonly double[] peaks = new double[WorkJob.LoudnessLength];
        private int sequence;
        private double at;

        public void Send(string state, string? reason = null, int? from = null, double[]? values = null, int place = 2)
        {
            values ??= [];
            if (from is int start)
            {
                Array.Copy(values, 0, peaks, start, values.Length);
                at = duration * (start + values.Length) / peaks.Length;
            }
            scene.Apply(new WorkUpdate(new WorkJob("demo", "loudness", state, reason, state == "queued" ? place : 0,
                at, duration, ++sequence, (double[])peaks.Clone(), [], []), from, values, [], []));
        }

        public void Chunk(int start, int count, double level = .5) =>
            Send("working", from: start, values: Enumerable.Repeat(level, count).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueueShowsPlaceUntilWorkStarts(bool animate)
    {
        var scene = new GardenScene { Animate = animate };
        var stream = new Stream(scene);
        stream.Send("queued");
        scene.Advance(10);
        Assert.Equal("В очереди вторая", scene.Message);
        Assert.Equal(0, Hero(scene, "HM").PositionSeconds);
        Assert.Equal(animate ? "дома.ждёт" : "итог", Home(scene));
        stream.Send("queued", place: 1);
        Assert.Equal("В очереди первая", scene.Message);
        stream.Send("working");
        Assert.Null(scene.Message);
    }

    [Theory]
    [InlineData("offline", "Файл в облаке — откройте его, чтобы скачать", true, false)]
    [InlineData("missing", "Исходного файла нет", true, true)]
    [InlineData("offline", "Файл в облаке — откройте его, чтобы скачать", false, true)]
    [InlineData("missing", "Исходного файла нет", false, false)]
    public void UnavailableRecordingSettlesWithReason(string reason, string message, bool animate, bool queued)
    {
        var scene = new GardenScene { Animate = animate };
        var stream = new Stream(scene);
        if (queued) stream.Send("queued");
        stream.Send("skipped", reason);
        Assert.Equal(message, scene.Message);
        Assert.Equal("итог", Tractor(scene));
        Assert.Equal("итог", Home(scene));
        if (animate) Assert.Equal(queued ? "TR-19" : reason == "offline" ? "TR-17" : "TR-18", Hero(scene, "TR").TransitionId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SkippedSilenceFromStreamShowsFinalWords(bool animate)
    {
        var scene = new GardenScene { Animate = animate };
        var stream = new Stream(scene);
        stream.Chunk(0, 1000, 0);
        scene.Advance(2);
        stream.Send("skipped", "silence");
        Assert.Equal("Тихо — ничего не слышно", scene.Message);
        if (animate) scene.Advance(30);
        Assert.Equal("итог", Tractor(scene));
        Assert.Equal("итог", Home(scene));
    }

    [Fact]
    public void BusyWithoutMotionShowsReasonAndResumes()
    {
        var scene = new GardenScene { Animate = false };
        var stream = new Stream(scene);
        stream.Chunk(0, 500);
        stream.Send("skipped", "busy");
        Assert.Equal("Ждёт: идёт звонок", scene.Message);
        Assert.Equal("итог", Home(scene));
        Assert.Equal("итог", Tractor(scene));
        stream.Send("queued");
        Assert.Equal("В очереди вторая", scene.Message);
        stream.Send("working");
        Assert.Null(scene.Message);
    }

    [Theory]
    [InlineData("sound", "Звук есть, а слов не разобрать")]
    [InlineData("unknown", "Слов не разобрать")]
    public void NoSpeechRecordingShowsDocumentedWords(string reason, string message)
    {
        var scene = new GardenScene { Animate = false };
        scene.OpenReady(100, new double[1000]);
        scene.ShowNoSpeech(reason);
        Assert.Equal(message, scene.Message);
        Assert.Equal("итог", Home(scene));
    }

    [Fact]
    public void NormalDemoFlowReturnsHome()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Send("queued");
        Assert.Equal("дома.ждёт", Home(scene));
        Assert.Equal("в очереди", Tractor(scene));
        stream.Send("working");
        Assert.Equal("летит", Home(scene));
        for (int i = 0; i < 10; i++)
        {
            scene.Advance((i + 1) * .25);
            stream.Chunk(i * 100, 100);
        }
        Assert.Equal("работает.пашет", Tractor(scene));
        stream.Send("done");
        scene.Advance(15);
        Assert.Equal("итог", Tractor(scene));
        Assert.Equal("итог", Home(scene));
        Assert.Equal(100, Hero(scene, "TR").PositionSeconds);
        Assert.Equal(0, Hero(scene, "HM").PositionSeconds);
    }

    [Fact]
    public void SilenceIsMeasuredAlongRecording()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Send("working");
        stream.Chunk(0, 1000, 0);
        bool looked = false, smoked = false;
        for (int i = 1; i <= 200; i++)
        {
            scene.Advance(i * .05);
            var tractor = Hero(scene, "TR");
            if (tractor.State == "работает.смотрит")
            {
                Assert.True(tractor.PositionSeconds >= MotionTimings.Seconds("silence_look"));
                looked = true;
            }
            if (tractor.State == "работает.курит")
            {
                Assert.True(tractor.PositionSeconds >= MotionTimings.Seconds("silence_smoke"));
                smoked = true;
            }
        }
        Assert.True(looked);
        Assert.True(smoked);
        stream.Send("done", "silence");
        scene.Advance(20);
        Assert.Equal("Тихо — ничего не слышно", scene.Message);
        Assert.Equal("итог", Tractor(scene));
        Assert.Equal("итог", Home(scene));
    }

    [Fact]
    public void FailureKeepsPloughedPositionAndReturnsHome()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Chunk(0, 500);
        scene.Advance(2.5);
        var position = Hero(scene, "TR").PositionSeconds;
        stream.Send("failed", "error");
        Assert.Equal("итог", Tractor(scene));
        Assert.Equal("возвращается", Home(scene));
        scene.Advance(10);
        Assert.Equal(position, Hero(scene, "TR").PositionSeconds);
        Assert.Equal("итог", Home(scene));
        Assert.Equal("Громкость посчитать не удалось", scene.Message);
    }

    [Fact]
    public void BusyPausesAndResumesAtTheSamePlace()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Chunk(0, 500);
        scene.Advance(2.5);
        var position = Hero(scene, "TR").PositionSeconds;
        stream.Send("skipped", "busy");
        scene.Advance(10);
        Assert.Equal("ждёт.звонка", Tractor(scene));
        Assert.Equal(position, Hero(scene, "TR").PositionSeconds);
        stream.Send("queued");
        stream.Send("working");
        stream.Chunk(500, 500);
        scene.Advance(12);
        Assert.True(Hero(scene, "TR").PositionSeconds > position);
        stream.Send("done");
        scene.Advance(30);
        Assert.Equal("итог", Home(scene));
    }

    [Fact]
    public void DisabledAnimationsShowAvailableDataImmediately()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Chunk(0, 300);
        scene.Advance(2);
        scene.Animate = false;
        Assert.Equal("итог", Tractor(scene));
        Assert.Equal("итог", Home(scene));
        Assert.Equal(30, Hero(scene, "TR").PositionSeconds);
        stream.Chunk(300, 200);
        Assert.Equal(50, Hero(scene, "TR").PositionSeconds);
        stream.Send("failed", "error");
        Assert.Equal("Громкость посчитать не удалось", scene.Message);
    }

    [Fact]
    public void TractorCannotPassContiguousReadyPeaks()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Chunk(0, 100);
        stream.Chunk(200, 100);
        scene.Advance(100);
        Assert.Equal(10, Hero(scene, "TR").PositionSeconds);
        Assert.Equal("ждёт.данных", Tractor(scene));
        stream.Chunk(100, 100);
        stream.Chunk(300, 100);
        scene.Advance(200);
        Assert.Equal(40, Hero(scene, "TR").PositionSeconds);
        Assert.All(scene.Heroes, h => Assert.InRange(h.Progress, 0, 1));
    }

    [Fact]
    public void WaitingWithoutPeaksDoesNotCountAsSilence()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Chunk(0, 40, 0);
        scene.Advance(100);
        Assert.Equal(4, Hero(scene, "TR").PositionSeconds);
        Assert.Equal("ждёт.данных", Tractor(scene));
        stream.Chunk(40, 200, 0);
        scene.Advance(101);
        Assert.Equal("работает.смотрит", Tractor(scene));
    }

    [Fact]
    public void WaitsForDownstreamWorkBeforeReturning()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Chunk(0, 1000);
        scene.Apply(new WorkUpdate(new WorkJob("demo", "speakers", "working", null, 0, 0, 100, 1, [], [], []), null, [], [], []));
        stream.Send("done");
        scene.Advance(20);
        Assert.Equal("в конце", Tractor(scene));
        Assert.Equal("работает", Home(scene));
        scene.Apply(new WorkUpdate(new WorkJob("demo", "speakers", "done", null, 0, 100, 100, 2, [], [], []), null, [], [], []));
        scene.Advance(30);
        Assert.Equal("итог", Home(scene));
    }

    [Fact]
    public void ReadyRecordHasNoTractorDeparture()
    {
        var scene = new GardenScene();
        scene.OpenReady(100, Enumerable.Repeat(.5, 1000).ToArray());
        Assert.Equal("итог", Tractor(scene));
        Assert.Equal(100, Hero(scene, "TR").PositionSeconds);
        scene.ToggleSpeakers();
        Assert.Equal("складывается", Home(scene));
        scene.Advance(MotionTimings.Seconds("fold") / 2);
        Assert.Equal(.5, Hero(scene, "HM").Progress, 6);
        scene.Advance(20);
        Assert.Equal("итог", Home(scene));
        Assert.Equal("итог", Tractor(scene));
    }

    [Fact]
    public void MowerStartsWhenItHasArrivedAndGoesStraightHome()
    {
        var scene = Ready();
        scene.ToggleSpeakers(false);
        double drive = 0;
        string last = "";
        var states = new List<string>();
        for (double now = .01; now < 8; now += .01)
        {
            scene.Advance(now);
            string home = Home(scene);
            if (home != last) states.Add(last = home);
            var ribbon = scene.Ribbon;
            // Until the tractor is there the signs stand as they did.
            if (home is "складывается" or "летит" or "превращается.раздвоение") Assert.Equal("итог", ribbon.State);
            if (home == "работает") { Assert.True(ribbon.Progress - drive < .02); drive = ribbon.Progress; }
            if (home == "возвращается") Assert.Equal(1, ribbon.Progress);
            if (home != "итог") Assert.True(scene.HeroesMoving);
        }
        Assert.Equal(new[] { "складывается", "летит", "превращается.раздвоение", "работает", "возвращается", "разворачивается", "итог" }, states);
        Assert.Equal("скрыт", scene.Ribbon.State);
        Assert.False(scene.Trip);
    }

    [Theory]
    [InlineData(.2)]
    [InlineData(1.5)]
    [InlineData(3.2)]
    public void ClickOnTheWayIsDoneAfterThisDrive(double when)
    {
        var scene = Ready();
        scene.ToggleSpeakers(false);
        scene.Advance(when);
        scene.ToggleSpeakers(true);
        var before = scene.Ribbon;
        for (double now = when + .01; now < 15; now += .01)
        {
            scene.Advance(now);
            var ribbon = scene.Ribbon;
            if (ribbon.State != before.State) Assert.Equal(1, before.Progress, 1);
            before = ribbon;
        }
        Assert.Equal("итог", scene.Ribbon.State);
        Assert.Equal("итог", Home(scene));
    }

    [Fact]
    public void RecordingOpenedWithoutSignsSendsNobodyOut()
    {
        var scene = Ready();
        scene.ToggleSpeakers(false, fly: false);
        Assert.Equal("скрыт", scene.Ribbon.State);
        Assert.Equal("итог", Home(scene));
        Assert.False(scene.HeroesMoving);
    }

    private static GardenScene Ready()
    {
        var scene = new GardenScene();
        scene.OpenReady(100, Enumerable.Repeat(.5, 1000).ToArray(), [new(0, 50, 1, null, WorkSigns.Sure), new(50, 100, 2, null, WorkSigns.Sure)]);
        return scene;
    }

    [Fact]
    public void DefinitionsMatchDesignModel()
    {
        using var model = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "motion-model.json")));
        var root = model.RootElement;
        foreach (var hero in GardenModel.Heroes)
        {
            var expected = root.GetProperty("heroes").EnumerateArray().Single(h => h.GetProperty("id").GetString() == hero.Code);
            Assert.Equal(expected.GetProperty("states").EnumerateArray().Select(s => s.GetProperty("id").GetString()).Order(), hero.States.Order());
            var transitions = expected.GetProperty("transitions").EnumerateArray().Select(t => new MotionTransition(
                t.GetProperty("id").GetString()!, t.GetProperty("from").GetString()!, t.GetProperty("to").GetString()!,
                t.GetProperty("cause").GetProperty("kind").GetString()!, t.GetProperty("cause").GetProperty("event").GetString()!,
                t.GetProperty("time").GetString())).ToArray();
            Assert.True(transitions.OrderBy(t => t.Id).SequenceEqual(hero.Transitions.OrderBy(t => t.Id)),
                $"{hero.Code}: missing or changed: {string.Join(", ", transitions.Except(hero.Transitions).Select(t => t.Id))}; extra or changed: {string.Join(", ", hero.Transitions.Except(transitions).Select(t => t.Id))}");
        }
        var timings = root.GetProperty("timings").EnumerateArray().ToDictionary(t => t.GetProperty("id").GetString()!,
            t => t.GetProperty("s").ValueKind == JsonValueKind.Null ? (double?)null : t.GetProperty("s").GetDouble());
        Assert.Equal(timings.OrderBy(t => t.Key), MotionTimings.Values.OrderBy(t => t.Key));
    }

    /// <summary>A name in both tables means one time. "settle" is the exception: here a tile settles, there a lantern.</summary>
    [Fact]
    public void SharedNamesHaveTheTimeOfBusyGarden()
    {
        var shared = MotionTimings.Values.Where(t => t.Key != "settle" && BusyGarden.Motion.Data.Timings.All.ContainsKey(t.Key)).ToArray();
        Assert.Contains(shared, t => t.Key == "card");
        Assert.All(shared, t => Assert.Equal(BusyGarden.Motion.Data.Timings.Get(t.Key).Seconds, t.Value));
    }

    [Fact]
    public void OpenReadyWithMotionDisabled()
    {
        var scene = new GardenScene { Animate = false };
        scene.OpenReady(10, new double[WorkJob.LoudnessLength]);
        Assert.All(scene.Heroes, hero => Assert.Equal("итог", hero.State));
        Assert.Equal(10, scene.Heroes.Single(hero => hero.Code == "TR").PositionSeconds);
    }
    private static void Speakers(GardenScene scene, string state, WorkSpeakerPiece[] added, WorkSpeakerPiece[]? revised = null, string? reason = null)
    {
        scene.Apply(new WorkUpdate(new WorkJob("demo", "speakers", state, reason, 0, 0, 100, 1, [], [], added), null, [], [], added, revised));
    }

    [Fact]
    public void GardenerCannotPassTractor()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Chunk(0, 300);
        Speakers(scene, "working", [new(0, 100, 1, null, WorkSigns.Sure)]);
        for (int i = 1; i <= 200; i++)
        {
            scene.Advance(i * .05);
            Assert.True(Hero(scene, "GD").PositionSeconds <= Hero(scene, "TR").PositionSeconds);
        }
        Assert.Equal("ждёт", Hero(scene, "GD").State);
    }

    [Fact]
    public void GardenerFollowsTractorAndPlantsWhileChunksArrive()
    {
        var scene = new GardenScene();
        var stream = new Stream(scene);
        stream.Send("queued");
        scene.Advance(.25);
        stream.Send("working");
        for (int step = 0; step < 8; step++)
        {
            double arrival = .5 + step * .25;
            for (double time = arrival - .2; time < arrival; time += .05)
            {
                scene.Advance(time);
                Assert.InRange(Hero(scene, "GD").PositionSeconds, 0, Hero(scene, "TR").PositionSeconds);
            }
            scene.Advance(arrival);
            stream.Chunk(step * 100, 100);
            Speakers(scene, "working", [new(step * 10, (step + 1) * 10, step % 3 + 1, null, WorkSigns.Sure)]);
        }

        // He flies out of his own button later than the tractor: give him time to walk.
        scene.Advance(3.4);
        Assert.True(Hero(scene, "GD").PositionSeconds >= 10);
        Assert.True(scene.Signs.Count(sign => sign.Motion.State == "стоит.у_борозды") >= 2);
        Assert.InRange(Hero(scene, "GD").PositionSeconds, 0, Hero(scene, "TR").PositionSeconds);
        Assert.NotEqual("итог", Tractor(scene));
    }

    [Fact]
    public void ReviseReplantsOnlyChangedSigns()
    {
        var scene = new GardenScene();
        WorkSpeakerPiece[] before = [new(0, 50, 1, null, WorkSigns.Sure), new(50, 100, 2, null, WorkSigns.Sure)];
        scene.OpenReady(100, new double[1000], before);
        scene.FindSpeakers();
        Speakers(scene, "working", before);
        scene.Advance(3);
        Speakers(scene, "done", [], [before[0], before[1] with { Speaker = 3 }]);
        Assert.Null(scene.Signs[0].Previous);
        Assert.Equal(before[1], scene.Signs[1].Previous);
        scene.Advance(30);
        Assert.All(scene.Signs, sign => Assert.Null(sign.Previous));
    }

    [Fact]
    public void DisabledAnimationsSettleRevisedSignsImmediately()
    {
        var scene = new GardenScene { Animate = false };
        scene.OpenReady(100, new double[1000]);
        Speakers(scene, "done", [], [new(0, 100, 1, null, WorkSigns.Sure)]);
        Assert.Equal("итог", Hero(scene, "GD").State);
        Assert.Equal("итог", Assert.Single(scene.Signs).Motion.State);
        scene.ToggleSpeakers(false);
        Assert.Equal("скрыт", Hero(scene, "ZN").State);
    }

    private static List<string> Way(GardenScene scene, double from, double to)
    {
        var states = new List<string>();
        for (var at = from; at <= to; at += .02)
        {
            scene.Advance(at);
            var state = Hero(scene, "GD").State;
            if (states.LastOrDefault() != state) states.Add(state);
        }
        return states;
    }

    [Fact]
    public void GardenerOfReadyRecordingFliesFromHisButtonAndBack()
    {
        var scene = Ready();
        WorkSpeakerPiece[] pieces = [new(0, 50, 1, null, WorkSigns.Sure), new(50, 100, 2, null, WorkSigns.Sure)];
        Speakers(scene, "working", pieces);
        Assert.Equal(["складывается", "летит", "превращается", "работает.идёт"], Way(scene, .02, 1.6).Take(4));
        // He stays while the work goes on, however long nothing new comes.
        Assert.StartsWith("работает.", Way(scene, 1.62, 30)[^1]);
        Speakers(scene, "done", [], pieces);
        var back = Way(scene, 30.02, 40);
        Assert.Equal(["возвращается", "улетает", "раскрывается", "итог"], back.TakeLast(4));
        Assert.Equal("итог", Home(scene));
    }

    [Fact]
    public void StoppedGardenerGoesHomeAndOutAgain()
    {
        var scene = Ready();
        Speakers(scene, "working", []);
        scene.Advance(2);
        Speakers(scene, "skipped", [], reason: "stopped");
        Assert.Null(scene.Message);
        Assert.Contains("улетает", Way(scene, 2.02, 2.8));
        Speakers(scene, "working", []);
        var states = Way(scene, 2.82, 6);
        Assert.Contains("складывается", states);
        Assert.StartsWith("работает.", states[^1]);
    }
}
