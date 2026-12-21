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

        public void Send(string state, string? reason = null, int? from = null, double[]? values = null)
        {
            values ??= [];
            if (from is int start)
            {
                Array.Copy(values, 0, peaks, start, values.Length);
                at = duration * (start + values.Length) / peaks.Length;
            }
            scene.Apply(new WorkUpdate(new WorkJob("demo", "loudness", state, reason, state == "queued" ? 2 : 0,
                at, duration, ++sequence, (double[])peaks.Clone(), [], []), from, values, [], []));
        }

        public void Chunk(int start, int count, double level = .5) =>
            Send("working", from: start, values: Enumerable.Repeat(level, count).ToArray());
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
    [Fact]
    public void OpenReadyWithMotionDisabled()
    {
        var scene = new GardenScene { Animate = false };
        scene.OpenReady(10, new double[WorkJob.LoudnessLength]);
        Assert.All(scene.Heroes, hero => Assert.Equal("итог", hero.State));
        Assert.Equal(10, scene.Heroes.Single(hero => hero.Code == "TR").PositionSeconds);
    }
}

