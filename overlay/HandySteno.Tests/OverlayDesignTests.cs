using System.Drawing;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class OverlayDesignTests
{
    [Theory]
    [InlineData(null, "ink")]
    [InlineData("", "ink")]
    [InlineData("unknown", "ink")]
    [InlineData("sea", "sea")]
    [InlineData("berry", "berry")]
    [InlineData("old", "old")]
    public void ReadsPaletteOrUsesInk(string? stored, string expected) => Assert.Equal(expected, Palettes.Find(stored).Id);

    [Fact]
    public void PaletteButtonsHaveReadableTextInBothThemes()
    {
        foreach (var palette in Palettes.Choices)
        foreach (var colors in new[] { palette.Light, palette.Dark })
        {
            var foreground = Luminance(colors.OnAccent.Argb);
            var background = Luminance(colors.Accent.Argb);
            Assert.True((Math.Max(foreground, background) + 0.05) /
                        (Math.Min(foreground, background) + 0.05) >= 4.5, palette.Name);
        }

        static double Luminance(uint color)
        {
            static double Linear(uint channel)
            {
                var srgb = (channel & 255) / 255.0;
                return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(color >> 16) + 0.7152 * Linear(color >> 8) + 0.0722 * Linear(color);
        }
    }

    [Theory]
    [InlineData(true, false, 2999, "слышно")]
    [InlineData(true, false, 3000, "тихо")]
    [InlineData(null, false, 90000, "тихо")]
    [InlineData(true, true, 0, "проверьте микрофон")]
    [InlineData(false, true, 10000, "не записывается")]
    public void DescribesTrack(bool? recording, bool quietMic, int milliseconds, string expected) =>
        Assert.Equal(expected, SoundState.Describe(recording, false, quietMic, TimeSpan.FromMilliseconds(milliseconds)));

    [Fact]
    public void MutedMicrophoneIsNamedUnlessNothingIsRecorded()
    {
        Assert.Equal("микрофон выключен", SoundState.Describe(true, true, true, TimeSpan.FromMinutes(5)));
        Assert.Equal("не записывается", SoundState.Describe(false, true, false, TimeSpan.Zero));
        Assert.Equal("похоже, включён", SoundState.Describe(true, false, false, TimeSpan.Zero, "heard"));
        Assert.Equal("состояние неизвестно", SoundState.Describe(true, false, true, TimeSpan.FromMinutes(5), "unknown"));
    }

    [Fact]
    public void EveryRayTurnsIntoOneStrokeAndBack()
    {
        foreach (var strokes in new[] { MicShape.Large, MicShape.Small })
        {
            var count = strokes.Length;
            Assert.True(count is 48 or 24);
            Assert.Equal(count / 4, strokes.Count(stroke => stroke.Cut));
            for (var i = 0; i < count; i++)
            {
                Assert.Equal(0, MicShape.Share(i, count, 0, muted: true), 6);
                Assert.Equal(1, MicShape.Share(i, count, MicShape.Seconds, muted: true), 6);
                Assert.Equal(0, MicShape.Share(i, count, MicShape.Seconds, muted: false), 6);
                var ray = new System.Numerics.Vector2(0, -1);
                var (start, end) = strokes[i].From(ray, 0.86, 0.1, 0);
                Assert.Equal(-0.86, (start.Y + end.Y) / 2, 4);
                (start, end) = strokes[i].From(ray, 0.86, 0.1, 1);
                Assert.Equal(strokes[i].Center.X, (start.X + end.X) / 2, 4);
                Assert.InRange((end - start).Length(), 0.01, 0.25);
            }
        }
    }

    [Fact]
    public void LoudnessKeepsTheDecibelScale()
    {
        Assert.Equal(0, SoundState.Loudness(0));
        Assert.Equal(0.7, SoundState.Loudness(0.1), 6);
        Assert.Equal(1, SoundState.Loudness(1));
        Assert.False(SoundState.Audible(0.001));
        Assert.True(SoundState.Audible(0.01));
    }

    [Fact]
    public void PlacesSettingsOnEitherSideAndClampsToTheMonitorWorkArea()
    {
        var secondary = new Rectangle(-1920, -180, 1920, 1000);
        var size = new Size(990, 740);
        Assert.Equal(new Rectangle(-1480, 0, 990, 740),
            SettingsPlacement.Beside(new Rectangle(-1920, 0, 430, 600), secondary, size, 10));
        Assert.Equal(new Rectangle(-1460, 80, 990, 740),
            SettingsPlacement.Beside(new Rectangle(-460, 310, 460, 500), secondary, size, 10));
        Assert.Equal(secondary,
            SettingsPlacement.Beside(new Rectangle(-820, 200, 400, 500), secondary, new Size(2000, 1500), 10));
    }

    [Fact]
    public void PlacesMeetingMinutesOnTheLeftUnlessThereIsNoRoom()
    {
        var work = new Rectangle(-1920, -180, 1920, 1000);
        var size = new Size(360, 600);
        Assert.Equal(new Rectangle(-1200, 100, 360, 600),
            SettingsPlacement.Beside(new Rectangle(-830, 100, 430, 600), work, size, 10, preferLeft: true));
        Assert.Equal(new Rectangle(-1480, 220, 360, 600),
            SettingsPlacement.Beside(new Rectangle(-1920, 310, 430, 600), work, size, 10, preferLeft: true));
    }
}
