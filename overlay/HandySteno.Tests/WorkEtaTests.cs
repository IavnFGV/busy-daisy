using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class WorkEtaTests
{
    [Fact]
    public void EqualSpeedGivesTimeLeft()
    {
        var eta = new WorkEta();
        eta.Add("text", "working", 0, 120, 0);
        eta.Add("text", "working", 10, 120, 10);
        Assert.Equal(110, eta.Left("text")!.Value, 3);
    }

    [Fact]
    public void NoDurationGivesNoEstimate()
    {
        var eta = new WorkEta();
        eta.Add("text", "working", 0, null, 0);
        eta.Add("text", "working", 10, null, 10);
        Assert.Null(eta.Left("text"));
    }

    [Fact]
    public void ShortHistoryGivesNoEstimate()
    {
        var eta = new WorkEta();
        eta.Add("text", "working", 0, 60, 0);
        eta.Add("text", "working", 2, 60, 2);
        Assert.Null(eta.Left("text"));
        eta.Add("text", "working", 3, 60, 3);
        Assert.Equal(57, eta.Left("text")!.Value, 3);
    }

    [Fact]
    public void StalledOrRewoundWorkGivesNoEstimate()
    {
        var eta = new WorkEta();
        eta.Add("text", "working", 5, 60, 0);
        eta.Add("text", "working", 5, 60, 5);
        Assert.Null(eta.Left("text"));
        eta.Add("text", "working", 4, 60, 10);
        Assert.Null(eta.Left("text"));
    }

    [Fact]
    public void FinishedStagesAreReady()
    {
        var eta = new WorkEta();
        eta.Add("text", "done", 60, 60, 10);
        Assert.Equal(0, eta.Left("text"));
        eta.Add("loudness", "skipped", null, 60, 10);
        Assert.Equal(0, eta.Left("loudness"));
        eta.Add("speakers", "failed", null, 60, 10);
        Assert.Equal(0, eta.Left("speakers"));
        eta.Add("frames", "queued", null, 60, 10);
        Assert.Null(eta.Left("frames"));
    }

    [Fact]
    public void TotalFollowsStageOrder()
    {
        var eta = new WorkEta();
        eta.Add("loudness", "queued", null, 300, 0);
        eta.Add("text", "queued", null, 300, 0);
        eta.Add("speakers", "queued", null, 300, 0);
        Assert.Null(eta.Total());

        eta.Add("loudness", "working", 0, 300, 0);
        eta.Add("loudness", "working", 10, 300, 10);
        eta.Add("text", "queued", null, 300, 10);
        Assert.Null(eta.Total());

        eta.Add("loudness", "done", 300, 300, 12);
        eta.Add("text", "working", 0, 300, 12);
        eta.Add("text", "working", 10, 300, 22);
        Assert.Equal(290, eta.Total()!.Value, 3);
    }

    [Fact]
    public void TotalTakesMaxOfRunningStages()
    {
        var eta = new WorkEta();
        eta.Add("loudness", "working", 0, 300, 0);
        eta.Add("loudness", "working", 10, 300, 10);
        eta.Add("text", "working", 0, 300, 0);
        eta.Add("text", "working", 20, 300, 10);
        Assert.Equal(290, eta.Total()!.Value, 3);
        eta.Add("loudness", "done", 300, 300, 10);
        Assert.Equal(140, eta.Total()!.Value, 3);
    }

    [Fact]
    public void TotalIsZeroWhenAllReadyAndIgnoresFrames()
    {
        var eta = new WorkEta();
        eta.Add("loudness", "done", 60, 60, 5);
        eta.Add("text", "skipped", null, 60, 5);
        eta.Add("speakers", "failed", null, 60, 5);
        eta.Add("frames", "working", 0, 60, 0);
        Assert.Equal(0, eta.Total());
    }

    [Fact]
    public void OldHistoryLeavesTheWindow()
    {
        var eta = new WorkEta();
        eta.Add("text", "working", 0, 100, 0);
        eta.Add("text", "working", 10, 100, 10);
        eta.Add("text", "working", 20, 100, 30);
        // The point at 0 s is gone: from 10 s to 30 s the position moved 10 s at speed 0.5 s/s, 80 s left.
        Assert.Equal(160, eta.Left("text")!.Value, 3);
    }

    [Fact]
    public void ResetForgetsEverything()
    {
        var eta = new WorkEta();
        eta.Add("loudness", "done", 60, 60, 5);
        eta.Add("text", "done", 60, 60, 5);
        eta.Add("speakers", "done", 60, 60, 5);
        Assert.Equal(0, eta.Total());
        eta.Reset();
        Assert.Null(eta.Total());
        Assert.Null(eta.Left("text"));
    }

    [Theory]
    [InlineData(null, "считаем…")]
    [InlineData(0.0, "меньше минуты")]
    [InlineData(59.9, "меньше минуты")]
    [InlineData(60.0, "примерно 1 мин")]
    [InlineData(89.0, "примерно 1 мин")]
    [InlineData(90.0, "примерно 2 мин")]
    [InlineData(150.0, "примерно 3 мин")]
    [InlineData(600.0, "примерно 10 мин")]
    public void TimeLeftWords(double? seconds, string expected) => Assert.Equal(expected, FileText.Left(seconds));
}
