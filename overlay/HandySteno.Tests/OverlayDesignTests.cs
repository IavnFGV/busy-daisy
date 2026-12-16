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
            var foreground = Luminance(colors.OnAccent);
            var background = Luminance(colors.Accent);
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
        Assert.Equal(expected, SoundState.Describe(recording, quietMic, TimeSpan.FromMilliseconds(milliseconds)));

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
}
