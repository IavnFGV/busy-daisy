using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class GardenStripTests
{
    [Fact]
    public void PlowStopsAtContiguousPeaks()
    {
        var model = new GardenModel();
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
        var model = new GardenModel();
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
        var model = new GardenModel();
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
        var model = new GardenModel();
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
        var model = new GardenModel();
        model.AddLoudness(0, new double[1000]);
        model.SetPlow(at, 100);
        model.Advance(0, false);
        Assert.Equal(expected, model.DriverPose);
    }
}
