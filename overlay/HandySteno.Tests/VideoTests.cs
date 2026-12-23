using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class VideoTests
{
    [Theory]
    [InlineData("video", false, true)]
    [InlineData("audio", false, false)]
    [InlineData("call", false, false)]
    [InlineData("video", true, false)]
    public void ButtonUsesSessionKindAndRecordingGuard(string kind, bool recording, bool visible) =>
        Assert.Equal(visible, VideoPlan.Button(kind, recording));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void MissingPictureDoesNotDisableSound(bool failed, bool opened)
    {
        Assert.Equal(failed ? VideoPlan.Cannot : VideoPlan.SoundOnly, VideoPlan.Message("video", false, failed, opened, false));
        var file = new FileWork("done", "done", 10, 10, null, new FileSource("video.mp4", "x", null));
        Assert.True(PlayerPlan.Choose(new(false, "folder", file, Source: new("format", ""), Video: true)).Playable);
    }

    [Fact]
    public void AudioAndLiveCallReplaceThePictureWithWords()
    {
        Assert.Equal("Здесь только звук", VideoPlan.Message("audio", false, true, true, true));
        Assert.Contains("Во время записи", VideoPlan.Message("video", true, false, true, true));
        Assert.Null(VideoPlan.Message("video", false, false, true, true));
        Assert.Equal("Открываем видео…", VideoPlan.Message("video", false, false, false, false));
    }

    [Fact]
    public void PendingSeekPauseAndSpeedSurviveOpeningInAnyOrder()
    {
        var transport = new MediaTransport();
        transport.Prepare(12, 1, true);
        transport.Playing = false;
        transport.Seek(34, 1.5);
        Assert.Equal((34d, 1.5, false), (transport.Position, transport.Speed, transport.Playing));
        transport.Prepare(transport.Position, 2, true);
        Assert.Equal((34d, 2d, true), (transport.Position, transport.Speed, transport.Playing));
        transport.SetSpeed(1.25);
        Assert.Equal((34d, 1.25, true), (transport.Position, transport.Speed, transport.Playing));
    }

    [Fact]
    public void VideoUsesOneWindowsSourceEvenWithWaveCompatibleSound()
    {
        var file = new FileWork("done", "done", 10, 10, null, new FileSource("video.avi", "x", null));
        Assert.Equal(SoundFrom.Windows, PlayerPlan.Choose(new(false, "folder", file, Video: true)).From);
        Assert.False(PlayerPlan.Choose(new(true, "folder", file, Video: true)).Playable);
        Assert.False(PlayerPlan.Choose(new(false, "folder", file, Video: true, WindowsFailed: true)).Playable);
    }

    [Fact]
    public void VideoPlaceRoundTripsWithOtherPreferences()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var options = new Preferences { VideoWindow = new(20, 30, 720, 500, true), Animation = false };
            Assert.True(options.Save(path));
            Assert.Equal(options, Preferences.Load(path).Options);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NearestFrameIsNullWhenThereAreNoFrames()
    {
        Assert.Null(FramePlan.Nearest(null, 12));
        Assert.Null(FramePlan.Nearest([], 12));
    }

    [Fact]
    public void NearestFrameWithOneFrameAlwaysTakesIt()
    {
        var only = new RecordingFrame("frame-00.jpg", 30, true);
        foreach (var time in new[] { -5d, 0d, 30d, 95d })
            Assert.Equal(only, FramePlan.Nearest([only], time));
    }

    [Fact]
    public void NearestFrameBeforeFirstAndAfterLastTakesTheEnd()
    {
        RecordingFrame[] frames =
        [
            new("a.jpg", 10, false),
            new("b.jpg", 30, false),
            new("c.jpg", 50, false),
        ];
        Assert.Equal(frames[0], FramePlan.Nearest(frames, 0));
        Assert.Equal(frames[2], FramePlan.Nearest(frames, 70));
    }

    [Fact]
    public void NearestFrameExactlyInTheMiddleTakesTheEarlierOne()
    {
        RecordingFrame[] frames =
        [
            new("a.jpg", 0, false),
            new("b.jpg", 10, false),
        ];
        Assert.Equal(frames[0], FramePlan.Nearest(frames, 5));
        Assert.Equal(frames[1], FramePlan.Nearest(frames, 5.1));
        Assert.Equal(frames[0], FramePlan.Nearest(frames, 4.9));
    }

    [Fact]
    public void NearestFrameIsOrderIndependentAndPrefersEarlierOnEqualTimes()
    {
        RecordingFrame[] frames =
        [
            new("late.jpg", 30, false),
            new("early.jpg", 10, false),
            new("same.jpg", 10, false),
        ];
        Assert.Equal(frames[1], FramePlan.Nearest(frames, 18));
        Assert.Equal(frames[1], FramePlan.Nearest(frames, 20));
    }

    [Fact]
    public void FrameCardStaysInsideWindowAndClearsTheLoupe()
    {
        Assert.Equal(6, FramePlan.CardLeft(20, 172, 6, 366));
        Assert.Equal(194, FramePlan.CardLeft(300, 172, 6, 366));
        Assert.Equal(-42, FramePlan.CardTop(90, 122, -300, 400));
        Assert.Equal(-296, FramePlan.CardTop(90, 122, -300, 400, clearAbove: -164));
        Assert.Equal(-300, FramePlan.CardTop(-250, 122, -300, 400));
        Assert.Equal(278, FramePlan.CardTop(500, 122, -300, 400));
    }

    [Fact]
    public async Task ClientReadsKindAndTitleAndClearsThemForOlderSessions()
    {
        var core = new MinutesTests.Core();
        var client = new CallClient(core);
        var seen = new List<(string, string?)>();
        client.PropertyChanged += (_, _) => seen.Add((client.Kind, client.Title));
        var run = client.RunAsync();
        core.Say("""{"type":"session","session":{"kind":"video","title":"Выдуманная лекция"}}""");
        core.Say("""{"type":"session_started","session":{"id":"older","utterances":[]}}""");
        core.End();
        await run;
        Assert.Contains(("video", "Выдуманная лекция"), seen);
        Assert.Equal(((string?)null, (string?)null), (client.Kind, client.Title));
    }

    [Fact]
    public void UprightFrameIsNotStretched()
    {
        Assert.Equal((0, 0, 160, 90), FramePlan.Fit(240, 135, 160, 90));
        var (x, y, width, height) = FramePlan.Fit(90, 160, 160, 90);
        Assert.Equal(90, height, 6);
        Assert.Equal(90.0 * 90 / 160, width, 6);
        Assert.Equal((160 - width) / 2, x, 6);
        Assert.Equal(0, y, 6);
    }
}
