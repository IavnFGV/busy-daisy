using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class WorkStageTextTests
{
    [Theory]
    [InlineData("loudness", "queued", null, false, "ждёт")]
    [InlineData("speakers", "queued", null, false, "после текста")]
    [InlineData("speakers", "queued", null, true, "ждёт")]
    [InlineData("text", "working", null, false, "22:32 из 48:00 · примерно 3 мин")]
    [InlineData("loudness", "done", null, false, "готово")]
    [InlineData("speakers", "skipped", "silence", false, "не нужно: речи нет")]
    public void DescribesStage(string job, string state, string? reason, bool textDone, string expected)
    {
        var work = new WorkJob("demo", job, state, reason, 0, 1352, 2880, 1, [], [], []);
        Assert.Equal(expected, WorkStageText.Status(job, work, textDone, 180));
    }

    [Fact]
    public void MissingStagesWait()
    {
        Assert.Equal("ждёт", WorkStageText.Status("text", null, false, null));
        Assert.Equal("после текста", WorkStageText.Status("speakers", null, false, null));
    }

    [Fact]
    public void RunningWithoutPositionIsStillRunning()
    {
        var work = new WorkJob("demo", "text", "working", null, 0, null, null, 1, [], [], []);
        Assert.Equal("идёт · считаем…", WorkStageText.Status("text", work, false, null));
    }

    [Fact]
    public void VoicesOfReadyRecordingAreNotStagesOfNewFile()
    {
        WorkJob Job(string job) => new("a", job, "working", null, 0, 1, 10, 1, [], [], []);
        FileWork File(string state) => new(state, state == "done" ? "done" : "speakers", 10, 10, null);
        Assert.False(WorkStageText.Stage(Job("speakers"), File("done")));
        Assert.True(WorkStageText.Stage(Job("speakers"), File("running")));
        Assert.True(WorkStageText.Stage(Job("loudness"), File("done")));
        Assert.False(WorkStageText.Stage(null, File("running")));
    }
}
