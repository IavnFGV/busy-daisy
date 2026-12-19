using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>The running call in the header of «Записи» and what happens to the call just saved.</summary>
public sealed class LiveCallUiTests
{
    [Theory]
    [InlineData(Phase.Loading, true)]
    [InlineData(Phase.Live, true)]
    [InlineData(Phase.Saving, true)]
    [InlineData(Phase.SaveFailed, false)]
    [InlineData(Phase.Done, false)]
    [InlineData(Phase.Idle, false)]
    public void ButtonShowsOnlyWhileRecordingOrSaving(Phase phase, bool expected)
    {
        Assert.Equal(expected, LiveCallUi.IsLive(phase));
        Assert.Equal(expected, LiveCallUi.ShowsButton(phase, recordsPage: true));
        Assert.False(LiveCallUi.ShowsButton(phase, recordsPage: false));
    }

    [Theory]
    [InlineData(-5, "Идёт звонок 0:00")]
    [InlineData(0, "Идёт звонок 0:00")]
    [InlineData(8, "Идёт звонок 0:08")]
    [InlineData(59, "Идёт звонок 0:59")]
    [InlineData(60, "Идёт звонок 1:00")]
    [InlineData(68, "Идёт звонок 1:08")]
    [InlineData(3599, "Идёт звонок 59:59")]
    [InlineData(3600, "Идёт звонок 60:00")]
    public void RunningTextShowsMinutesAndSeconds(int seconds, string text) =>
        Assert.Equal(text, LiveCallUi.RunningText(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void RunningTextDropsFractionalSeconds() =>
        Assert.Equal("Идёт звонок 1:08", LiveCallUi.RunningText(TimeSpan.FromSeconds(68.9)));

    [Fact]
    public void SavedCallOpensInTheListOrWhenWindowIsClosed()
    {
        Assert.Equal(LiveCallUi.SavedCallChoice.Open, LiveCallUi.DecideAfterSave(true, true, "saved", "saved"));
        Assert.Equal(LiveCallUi.SavedCallChoice.Open, LiveCallUi.DecideAfterSave(true, true, "other", "saved"));
        Assert.Equal(LiveCallUi.SavedCallChoice.Open, LiveCallUi.DecideAfterSave(false, false, "other", "saved"));
        Assert.Equal(LiveCallUi.SavedCallChoice.Open, LiveCallUi.DecideAfterSave(true, false, "saved", "saved"));
        Assert.Equal(LiveCallUi.SavedCallChoice.Open, LiveCallUi.DecideAfterSave(true, false, null, "saved"));
    }

    [Fact]
    public void AnotherOpenRecordGetsTheSavedNotice()
    {
        Assert.Equal(LiveCallUi.SavedCallChoice.Notice, LiveCallUi.DecideAfterSave(true, false, "other", "saved"));
        Assert.Equal(8, LiveCallUi.NoticeSeconds);
    }
}
