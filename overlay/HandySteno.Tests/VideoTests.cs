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
}
