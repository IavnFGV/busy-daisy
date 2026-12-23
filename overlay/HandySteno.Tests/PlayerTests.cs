using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class PlayerTests
{
    [Theory]
    [InlineData(759, true)]
    [InlineData(760, false)]
    [InlineData(1180, false)]
    public void ReadingColumns(double width, bool narrow) => Assert.Equal(narrow, PlayerPlan.NarrowReading(width));

    [Theory]
    [InlineData(false, false, true, true, true)]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, true, true, true, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, true, false, false)]
    public void PlayerKeysRespectFocus(bool modified, bool editing, bool focused, bool playable, bool expected) =>
        Assert.Equal(expected, PlayerPlan.AcceptKeys(modified, editing, focused, playable));
    private static FeedRow Row(int utterance, double start, double? end, int? speaker = 1, string track = Tracks.System, int offset = 0) =>
        new(utterance, track, start, new Part(offset, start, end, "слова", speaker, "Вера", "certain", null, false, false, false, false));

    private static readonly FeedRow[] Talk =
    [
        Row(1, 0.5, 4), Row(2, 6, 9, track: Tracks.Mic, speaker: 0), Row(3, 12, 20, speaker: 2), Row(3, 15, 20, speaker: 3, offset: 4),
    ];

    private static FileWork File(FileSource? source = null) =>
        new("done", "done", 1, 1, null, source ?? new FileSource("лекция.mp4", @"C:\x\лекция.mp4", null, 10, 10));

    [Fact]
    public void NothingSoundsWhileACallIsRecorded()
    {
        var choice = PlayerPlan.Choose(new(Recording: true, Folder: @"C:\calls\a", CallSound: true));
        Assert.Equal(SoundFrom.None, choice.From);
        Assert.Contains("во время записи", choice.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SoundFrom.None, PlayerPlan.Choose(new(true, @"C:\calls\a", File())).From);
    }

    [Fact]
    public void CallSoundIsHeardUntilItIsRemovedByTheTimeToKeepIt()
    {
        Assert.Equal(new PlayerChoice(SoundFrom.Call, null), PlayerPlan.Choose(new(false, @"C:\calls\a", CallSound: true)));
        Assert.Equal(PlayerPlan.Removed, PlayerPlan.Choose(new(false, @"C:\calls\a", SoundRemoved: true)).Message);
        Assert.Equal(PlayerPlan.NoSound, PlayerPlan.Choose(new(false, @"C:\calls\a")).Message);
        Assert.Equal(PlayerPlan.Elsewhere, PlayerPlan.Choose(new(false, null, CallSound: true)).Message);
    }

    [Fact]
    public void FilesGoToTheirPlayerOrSayWhyNot()
    {
        Assert.Equal(SoundFrom.Wave, PlayerPlan.Choose(new(false, "f", File())).From);
        // The program does not read this kind itself, so Windows tries it.
        Assert.Equal(SoundFrom.Windows, PlayerPlan.Choose(new(false, "f", File(), Source: new("format", ""))).From);
        var refused = PlayerPlan.Choose(new(false, "f", File(), Source: new("format", ""), WindowsFailed: true));
        Assert.Equal((SoundFrom.None, PlayerPlan.WindowsCannot), (refused.From, refused.Message));
        var changed = PlayerPlan.Choose(new(false, "f", File(), Source: new("different_file", "")));
        Assert.Equal(SoundFrom.None, changed.From);
        Assert.Contains("изменился", changed.Message);
        var lost = File(new FileSource("лекция.mp4", null, new("offline", "")));
        Assert.Contains("облаке", PlayerPlan.Choose(new(false, "f", lost, Source: new("offline", ""))).Message);
    }

    [Fact]
    public void PlacesStayInsideTheRecording()
    {
        Assert.Equal(0, PlayerPlan.Clamp(-3, 60));
        Assert.Equal(60, PlayerPlan.Clamp(75, 60));
        Assert.Equal(0, PlayerPlan.Clamp(double.NaN, 60));
        Assert.Equal(15, PlayerPlan.Nudge(10, 1, 60));
        Assert.Equal(0, PlayerPlan.Nudge(3, -1, 60));
        Assert.Equal(60, PlayerPlan.Nudge(58, 1, 60));
    }

    [Fact]
    public void LengthCoversTheWordsEvenWhenTheCallSaysLess()
    {
        Assert.Equal(20, PlayerPlan.Length(10, null, Talk));
        Assert.Equal(30, PlayerPlan.Length(10, 30, Talk));
        Assert.Equal(25, PlayerPlan.Length(25, 0, []));
    }

    [Fact]
    public void TheRowHeardIsTheLastOneBegun()
    {
        Assert.Equal(-1, PlayerPlan.Heard(Talk, 0.2));
        Assert.Equal(0, PlayerPlan.Heard(Talk, 0.46));
        Assert.Equal(0, PlayerPlan.Heard(Talk, 5));
        Assert.Equal(1, PlayerPlan.Heard(Talk, 6));
        Assert.Equal(3, PlayerPlan.Heard(Talk, 16));
        Assert.Equal(3, PlayerPlan.Heard(Talk, 500));
    }

    [Fact]
    public void JumpingToARowOrAnItemLandsOnItsStart()
    {
        // A click on the time of a row moves to its start, and that row becomes the heard one.
        foreach (var (row, i) in Talk.Select((row, i) => (row, i)))
            Assert.Equal(i, PlayerPlan.Heard(Talk, PlayerPlan.Clamp(row.Part.Start, PlayerPlan.Length(0, null, Talk))));
    }

    [Fact]
    public void TheSignTakesTheColorOfWhoeverSpeaks()
    {
        Assert.Equal(1, PlayerPlan.Voice(Talk, 2));
        Assert.Equal(0, PlayerPlan.Voice(Talk, 7));
        Assert.Null(PlayerPlan.Voice(Talk, 11)); // A pause between replies.
        Assert.Equal(3, PlayerPlan.Voice(Talk, 16));
    }

    [Fact]
    public void GardenUsesFeedTimesAndSpeakers()
    {
        var mine = Row(1, 2, 4, speaker: null, track: Tracks.Mic) with { StartS = 30 };
        var unknown = Row(2, 5, null, speaker: null);
        var manual = Row(3, 10, 12, speaker: 2);
        manual = manual with { Part = manual.Part with { Manual = true } };
        var weak = Row(4, 14, 15, speaker: 3);
        weak = weak with { Part = weak.Part with { Certainty = "weak" } };
        var overlap = Row(5, 16, 17, speaker: 2);
        overlap = overlap with { Part = overlap.Part with { Overlap = true } };
        Assert.Equal(new WorkSpeakerPiece[]
        {
            new(32, 34, 0, null, WorkSigns.Sure),
            new(5, 40, null, null, WorkSigns.Unknown),
            new(10, 12, 2, null, WorkSigns.Manual),
            new(14, 15, 3, null, WorkSigns.Weak),
            new(16, 17, 2, null, WorkSigns.Overlap)
        }, PlayerPlan.GardenSpeakers([mine, unknown, manual, weak, overlap], 40));
    }

    [Fact]
    public void UnrollRequiresReadyLoudness()
    {
        Assert.False(PlayerPlan.PlaysUnroll(null));
        Assert.False(PlayerPlan.PlaysUnroll([]));
        Assert.True(PlayerPlan.PlaysUnroll([0]));
    }

    [Fact]
    public void SpeedGoesRoundAndIsWrittenTheRussianWay()
    {
        Assert.Equal([1.25, 1.5, 2, 1], new[] { 1, 1.25, 1.5, 2 }.Select(PlayerPlan.NextSpeed));
        Assert.Equal(1, PlayerPlan.NextSpeed(3));
        Assert.Equal(["1×", "1,25×", "1,5×", "2×"], PlayerPlan.Speeds.Select(PlayerPlan.SpeedText));
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void FasterSpeechKeepsItsPitchAndLoudness(double speed)
    {
        const int rate = Soundtrack.Rate, seconds = 3;
        var tone = Enumerable.Range(0, rate * seconds).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 220 * i / rate))).ToArray();
        var stretch = new SpeechStretch(speed);
        var heard = new List<short>();
        var buffer = new short[1600];
        for (var at = 0; at < tone.Length; at += 1000)
        {
            stretch.Add(tone.AsSpan(at, Math.Min(1000, tone.Length - at)));
            int count;
            while ((count = stretch.Take(buffer)) > 0) heard.AddRange(buffer.Take(count));
        }
        Assert.InRange(heard.Count, rate * seconds / speed - 1200, rate * seconds / speed + 10);
        var middle = heard.Skip(800).Take(heard.Count - 1600).ToArray();
        Assert.InRange(middle.Max(sample => Math.Abs((int)sample)), 7000, 8600);
        // The same pitch: as many zero crossings per second as the tone has.
        var crossings = middle.Zip(middle.Skip(1)).Count(pair => pair.First < 0 != pair.Second < 0);
        Assert.InRange(crossings * (double)rate / middle.Length, 2 * 220 * .95, 2 * 220 * 1.05);
    }

    [Fact]
    public void UsualSpeedKeepsTheSoundAsItIs()
    {
        var random = new Random(5);
        var sound = Enumerable.Range(0, 9600).Select(_ => (short)random.Next(-9000, 9000)).ToArray();
        var stretch = new SpeechStretch(1);
        stretch.Add(sound);
        stretch.Add(new short[stretch.Rest]);
        var heard = new short[12000];
        var count = stretch.Take(heard);
        Assert.InRange(count, sound.Length, heard.Length);
        // The first piece only fades in.
        for (var i = 240; i < sound.Length; i++) Assert.InRange(heard[i] - sound[i], -1, 1);
    }

    [Fact]
    public void BothSidesOfAStereoSoundKeepTheirOwnPitch()
    {
        const int rate = 48000;
        var sound = Enumerable.Range(0, rate * 2 + 4000).SelectMany(i => new[] { 220, 330 }.Select(tone => (short)(8000 * Math.Sin(2 * Math.PI * tone * i / rate)))).ToArray();
        var stretch = new SpeechStretch(1.5, rate, 2);
        stretch.Add(sound);
        var heard = new short[1440 * 80];
        Assert.Equal(heard.Length, stretch.Take(heard));
        foreach (var (side, tone) in new[] { (0, 220), (1, 330) })
        {
            var one = heard.Where((_, i) => i % 2 == side).Skip(2000).ToArray();
            var crossings = one.Zip(one.Skip(1)).Count(pair => pair.First < 0 != pair.Second < 0);
            Assert.InRange(crossings * (double)rate / one.Length, 2 * tone * .95, 2 * tone * 1.05);
        }
    }

    [Fact]
    public void PictureIsBroughtToTheSoundOnceItHasSettled()
    {
        var sync = new PictureSync();
        // Windows as it was measured: every change of speed stops the picture for a while, then it goes evenly.
        foreach (var stop in new[] { .07, .115, .15 })
        {
            var (picture, sound, now, ratio, stands) = (-.8, 0.0, 10.0, 1.0, 0.0); // The picture starts late.
            void Set(double value) => (ratio, stands) = (value, now + stop);
            sync.Start(now);
            foreach (var speed in new[] { 1, 1.25, 1.5, 2, 1 })
            {
                if (speed != 1 || now > 11) Set(sync.Change(now, speed));
                var changes = 0;
                for (var step = 0; step < 400; step++)
                {
                    now += .015;
                    sound += .015 * speed;
                    if (now > stands) picture += .015 * ratio;
                    if (sync.Next(now, picture - sound, speed) is { } other) { Set(other); changes++; }
                }
                Assert.InRange(Math.Abs(picture - sound) / speed, 0, PictureSync.Allowed + .001);
                Assert.Equal(speed, ratio);
                Assert.InRange(changes, 0, 5);
            }
        }
    }

    [Fact]
    public void SpeedChangesOnTheWayWithoutAGapOrAClick()
    {
        const int rate = Soundtrack.Rate, piece = 960;
        var tone = Enumerable.Range(0, rate * 6).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 220 * i / rate))).ToArray();
        var stretch = new SpeechStretch(1);
        var place = new PlayedPlace(10, 1);
        stretch.Add(tone);
        var heard = new List<short>();
        var buffer = new short[piece];
        foreach (var speed in new[] { 1, 1.25, 1.5, 2, 1, 1.25 })
        {
            if (speed != stretch.Speed)
            {
                stretch.Change(speed);
                place.Change(heard.Count, speed);
            }
            for (var i = 0; i < 8; i++)
            {
                Assert.Equal(piece, stretch.Take(buffer));
                heard.AddRange(buffer);
            }
        }
        // 0.48 s at each speed.
        Assert.Equal(10 + .48 * (1 + 1.25 + 1.5 + 2 + 1 + 1.25), place.At(heard.Count), 6);
        Assert.Equal(10 + .48 + .24 * 1.25, place.At(piece * 12), 6);
        var sound = heard.Skip(480).ToArray();
        // The tone itself moves by 691 between two samples; a click would move further, a gap would be quiet.
        Assert.InRange(sound.Zip(sound.Skip(1)).Max(pair => Math.Abs(pair.First - pair.Second)), 0, 1000);
        foreach (var part in sound.Chunk(160).Where(part => part.Length == 160)) Assert.True(part.Max(sample => Math.Abs((int)sample)) > 6500);
    }

    [Fact]
    public void QuickVoiceAnswersLikeTheSearchThroughTheFeed()
    {
        var random = new Random(3);
        for (int round = 0; round < 30; round++)
        {
            // Overlapping rows, out of order, some without an end, a name or on the microphone.
            var feed = Enumerable.Range(0, round * 2).Select(i =>
            {
                double start = random.Next(60);
                var part = new Part(0, start, random.Next(6) == 0 ? null : start + random.Next(12), "", random.Next(5) == 0 ? null : random.Next(1, 4), "", null, null, false, false, false, false);
                return new FeedRow(i, random.Next(3) == 0 ? Tracks.Mic : Tracks.System, i, part);
            }).ToArray();
            var quick = PlayerPlan.VoiceOf(feed);
            for (double at = -1; at < 80; at += .25) Assert.Equal(PlayerPlan.Voice(feed, at), quick(at));
        }
    }
}
