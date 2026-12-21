using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class GardenStripTests
{
    [Fact]
    public void ReadyScaleAndLoupeKeepSpeakerLabels()
    {
        var model = GardenData.Ready(new double[1000],
            [new(10, 11, 2, null, WorkSigns.Sure), new(30, 31, null, null, WorkSigns.Unknown)], 60);
        var marks = GardenLayout.Place(model.Pieces, model.Duration, 400, 19);
        Assert.Equal(new[] { "Собеседник 2", "не понятно, кто говорит" }, marks.Select(mark => mark.Label));

        var loupe = GardenLayout.PlaceLoupe(marks, 0, 40, 320, 24, time => time * 8);
        Assert.Equal(marks.Select(mark => mark.Label), loupe.Select(mark => mark.Label));
    }

    [Fact]
    public void MarkFindsAllMatchingRowsByAbsoluteStart()
    {
        var part = new Part(0, 2, 3, "Test", 1, "Speaker", null, null, false, false, false, false);
        var first = new FeedRow(1, "system", 0, part, StartS: 10);
        var second = new FeedRow(2, "system", 0, part with { Start = 4 }, StartS: 10);
        var sameTime = new FeedRow(3, "mic", 0, part, StartS: 10);
        var unrelated = new FeedRow(4, "system", 0, part, StartS: 20);
        var heading = new FeedRow(-1, "system", 0, part, StartS: 10);
        var pieces = new WorkSpeakerPiece[] { new(14, 15, 1, null, WorkSigns.Sure), new(12, 13, 1, null, WorkSigns.Sure) };
        Assert.Equal(new[] { first, sameTime, second }, PlayerPlan.RowsForMark([second, first, unrelated, heading, sameTime], pieces));
        Assert.Empty(PlayerPlan.RowsForMark([unrelated], pieces));
    }

    [Theory]
    [InlineData(4, 4, true)]
    [InlineData(4, 5, false)]
    [InlineData(null, null, true)]
    [InlineData(4, null, false)]
    public void MarkOpensSpeakerMenuDirectlyForOneSpeaker(int? first, int? second, bool direct)
    {
        var part = new Part(0, 2, 3, "Test", first, "Speaker", null, null, false, false, false, false);
        var row = new FeedRow(1, "system", 0, part);
        var next = new FeedRow(2, "system", 0, part with { Speaker = second });
        Assert.Equal(direct, PlayerPlan.HasSingleSpeaker([row, next]));
        Assert.True(PlayerPlan.HasSingleSpeaker([row]));
        Assert.False(PlayerPlan.HasSingleSpeaker([]));
    }

    [Theory]
    [InlineData(1, "Только эта реплика")]
    [InlineData(2, "Эти 2 реплики")]
    [InlineData(4, "Эти 4 реплики")]
    [InlineData(5, "Эти 5 реплик")]
    [InlineData(11, "Эти 11 реплик")]
    [InlineData(14, "Эти 14 реплик")]
    [InlineData(21, "Эти 21 реплика")]
    [InlineData(22, "Эти 22 реплики")]
    [InlineData(112, "Эти 112 реплик")]
    public void SpeakerMenuTitleUsesRussianPlural(int count, string title) =>
        Assert.Equal(title, PlayerPlan.SpeakerMenuTitle(count));

    [Fact]
    public void ConfirmedReadyRevisionStartsGardenerEdit()
    {
        var scene = new HandySteno.Motion.GardenScene { Animate = true };
        var piece = new WorkSpeakerPiece(10, 11, 1, null, WorkSigns.Sure);
        scene.OpenReady(60, new double[1000], [piece]);
        var changed = piece with { Speaker = 2, Sign = WorkSigns.Manual };
        scene.ReviseReadySpeakers([changed]);
        Assert.Equal("GD-19", scene.Heroes[2].TransitionId);
        Assert.Equal(changed, Assert.Single(scene.Signs).Piece);
        Assert.Equal(piece, Assert.Single(scene.Signs).Previous);
    }

    [Fact]
    public void PlowStopsAtContiguousPeaks()
    {
        var model = new GardenData();
        model.SetPlow(90, 100);
        model.AddLoudness(100, new double[100]);
        model.Advance(10, true);
        Assert.Equal(0, model.Position);
        model.AddLoudness(0, new double[100]);
        model.Advance(10, true);
        Assert.Equal(20, model.Position);
        model.AddLoudness(0, new double[100]);
        Assert.Equal(200, model.Received);
    }

    [Fact]
    public void DepthIsSmoothedAndBounded()
    {
        var model = new GardenData();
        model.AddLoudness(0, new double[1000]);
        model.AddLoudness(50, [1]);
        Assert.InRange(model.Depth(50), 0.01, 11.99);
        Assert.True(model.Depth(49) < model.Depth(50));
        model.AddLoudness(0, Enumerable.Repeat(1d, 1000).ToArray());
        Assert.Equal(12, model.Depth(50));
    }

    [Fact]
    public void RevisionPreservesUnchangedPieces()
    {
        var model = new GardenData();
        var a = new WorkSpeakerPiece(0, 1, null, [1, 2], WorkSigns.Overlap);
        var b = new WorkSpeakerPiece(1, 2, 1, null, WorkSigns.Weak);
        model.AddSpeakers([a, b]);
        var changed = model.Revise([a with { Speakers = [1, 2] }, b with { Sign = WorkSigns.Sure }]);
        Assert.Single(changed);
        Assert.Same(a, model.Pieces[0]);
        Assert.Equal(WorkSigns.Sure, model.Pieces[1].Sign);
    }

    [Fact]
    public void ReducedMotionImmediatelyShowsAvailableData()
    {
        var model = new GardenData();
        model.AddLoudness(0, new double[1000]);
        model.SetPlow(100, 100);
        Assert.False(model.Advance(0, false));
        Assert.Equal(100, model.Position);
        Assert.Equal(2, model.DriverPose);
        model.Finish();
        Assert.True(model.Finished);
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(6, 1)]
    [InlineData(21, 2)]
    public void SilenceUsesRecordingTime(double at, int expected)
    {
        var model = new GardenData();
        model.AddLoudness(0, new double[1000]);
        model.SetPlow(at, 100);
        model.Advance(0, false);
        Assert.Equal(expected, model.DriverPose);
    }
    [Fact]
    public void FirstLoudnessStartsAndFinishWithoutPlowIsPossible()
    {
        var model = new GardenData();
        model.AddLoudness(0, new double[1000]);
        Assert.True(model.Started);
        model.Finish();
        Assert.True(model.Finished);
        Assert.False(model.Advance(0, false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.5)]
    [InlineData(1)]
    public void WaveFullyRaisesEveryBlade(double fraction)
    {
        Assert.Equal(1, GardenData.WaveRise(1, fraction), 10);
    }

    [Fact]
    public void FailureReportsUnfinishedStageAndResumeIsConsumed()
    {
        var model = new GardenData();
        Assert.Equal("Отложено", model.Stop("skipped", "other"));
        model.Stop("skipped", "busy");
        Assert.True(model.Busy);
        model.SetPlow(0, 100);
        Assert.True(model.Resume);
        Assert.False(model.Busy);
        model.ClearResume();
        Assert.False(model.Resume);
        Assert.Equal("Громкость посчитать не удалось", model.Stop("failed", "error"));
        Assert.True(model.Failed);
        model.AddLoudness(0, new double[1000]);
        Assert.Equal("Голоса разобрать не удалось", model.Stop("failed", "error"));
    }
    [Fact]
    public void ReadyUsesRecordingDurationIncludingTrailingSilence()
    {
        var model = GardenData.Ready(new double[1000], [new WorkSpeakerPiece(0, 10, 1, null, WorkSigns.Sure)], 120);
        Assert.Equal(120, model.Duration);
        Assert.Equal(120, model.Position);
        Assert.True(model.Finished);
        Assert.False(model.Resume);
        Assert.False(model.Busy);
        Assert.False(model.Failed);
    }
}
