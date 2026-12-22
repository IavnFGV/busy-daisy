using System.Globalization;
using System.Text.Json;
using HandySteno.Motion;
using Xunit;

namespace HandySteno.Tests;

public sealed class GrassPlanTests
{
    [Theory]
    [InlineData(.4, 1)]
    [InlineData(2, 1)]
    [InlineData(4.7, 1)]
    [InlineData(4.9, 3)]
    [InlineData(18, 9)]
    [InlineData(41, 9)]
    public void BladesFillTheStretchedPlace(double width, int count) => Assert.Equal(count, GrassPlan.Split(width));

    [Fact]
    public void BladesOfTheScaleKeepTheirPlaceInAnyZoom()
    {
        for (double width = 1; width < 3000; width *= 1.4)
        {
            int count = GrassPlan.Split(width);
            Assert.Contains(Enumerable.Range(0, count), j => Math.Abs((j + .5) / count - .5) < 1e-9);
        }
    }

    [Fact]
    public void SqueezedGrassIsThinnedAndTheRestIsWhole()
    {
        Assert.All(Enumerable.Range(0, 30), bar => Assert.True(GrassPlan.Shown(bar, 2)));
        Assert.Equal([1, 4, 7], Enumerable.Range(0, 9).Where(bar => GrassPlan.Shown(bar, .4)));
        Assert.Equal([4], Enumerable.Range(0, 9).Where(bar => GrassPlan.Shown(bar, .15)));
    }

    [Fact]
    public void TheMotionModelSaysHowTheGrassIsMown()
    {
        using var model = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "motion-model.json")));
        var text = model.RootElement.GetProperty("heroes").EnumerateArray().Single(h => h.GetProperty("id").GetString() == "FU")
            .GetProperty("transitions").EnumerateArray().Single(t => t.GetProperty("id").GetString() == "FU-9").GetProperty("cause").GetProperty("text").GetString();
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"стерня {GrassPlan.Stubble} точки"), text);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"за {GrassPlan.Edge} точек бледнеет до {GrassPlan.PaleTop * 100:0} %"), text);
    }

    [Fact]
    public void OnlyPlayedGrassIsMown()
    {
        Assert.Equal(1, GrassPlan.Top(-3));
        Assert.Equal(1, GrassPlan.Top(0));
        Assert.InRange(GrassPlan.Top(3), GrassPlan.PaleTop, .99);
        Assert.Equal(GrassPlan.PaleTop, GrassPlan.Top(8), 6);
        Assert.Equal(GrassPlan.PaleTop, GrassPlan.Top(500), 6);
    }
}
