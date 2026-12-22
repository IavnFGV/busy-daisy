using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class MenuIconShapeTests
{
    private const double JsRing = 0.69;

    [Theory]
    [InlineData(MenuIcon.Record, 25)]
    [InlineData(MenuIcon.Records, 49)]
    [InlineData(MenuIcon.Settings, 49)]
    [InlineData(MenuIcon.ShowCall, 49)]
    [InlineData(MenuIcon.Stop, 49)]
    [InlineData(MenuIcon.OpenFile, 49)]
    [InlineData(MenuIcon.Update, 49)]
    [InlineData(MenuIcon.Write, 49)]
    public void EveryIconHasFiniteStrokesWithinReachAndTailLast(MenuIcon icon, int expectedCount)
    {
        var strokes = MenuIconShape.Strokes(icon);
        Assert.Equal(expectedCount, strokes.Length);
        Assert.All(strokes, ray =>
        {
            Assert.True(double.IsFinite(ray.X) && double.IsFinite(ray.Y) && double.IsFinite(ray.Angle)
                        && double.IsFinite(ray.Half) && double.IsFinite(ray.Width)
                        && double.IsFinite(ray.Opacity) && double.IsFinite(ray.Fill));
            Assert.True(ray.Half > 0 && ray.Width > 0);
            Assert.Equal(1, ray.Opacity);
            Assert.Equal(1, ray.Fill);
            Assert.True(Math.Sqrt(ray.X * ray.X + ray.Y * ray.Y) + ray.Half <= 1.5);
        });

        var bodyWidth = icon == MenuIcon.Record ? 0.055 / JsRing : 0.055 * 24 / 48 / JsRing;
        Assert.All(strokes[..^1], ray => Assert.Equal(bodyWidth, ray.Width, 9));
        Assert.Equal(bodyWidth * 1.15, strokes[^1].Width, 9);
    }

    [Fact]
    public void TailIsTheLastStrokeOfEachChosenIcon()
    {
        Assert.Equal(22, Enum.GetValues<MenuIcon>().Length);
        CheckTail(MenuIcon.Record, 0, 0, RaySignShape.TailAngle, 0.05);
        CheckTail(MenuIcon.Records, -0.47, -0.54, 1.5708, 0.22);
        CheckTail(MenuIcon.Settings, -0.575, -0.35, 1.5708, 0.115);
        CheckTail(MenuIcon.ShowCall, 0, 0, 3.1416, 0.07);
        CheckTail(MenuIcon.Stop, 0, 0.28, 1.5708, 0.23);
        CheckTail(MenuIcon.OpenFile, -0.52, -0.56, 1.5708, 0.21);
        CheckTail(MenuIcon.Update, 0, -0.02, 3.1416, 0.32);
        CheckTail(MenuIcon.Write, -0.385, -0.225, 2.2565, 0.4474);
    }

    [Theory]
    [InlineData(MenuIcon.Phone)]
    [InlineData(MenuIcon.Camera)]
    [InlineData(MenuIcon.Speaker)]
    [InlineData(MenuIcon.Project)]
    [InlineData(MenuIcon.Rename)]
    [InlineData(MenuIcon.Delete)]
    [InlineData(MenuIcon.Close)]
    [InlineData(MenuIcon.More)]
    [InlineData(MenuIcon.Back)]
    [InlineData(MenuIcon.Play)]
    [InlineData(MenuIcon.Minutes)]
    [InlineData(MenuIcon.Look)]
    [InlineData(MenuIcon.Mic)]
    [InlineData(MenuIcon.People)]
    public void KindIconsGatherIntoTheDaisyAndItsTailRuns(MenuIcon icon)
    {
        Assert.InRange(MenuIconShape.Strokes(icon).Length, 13, 49);
        Assert.All(MenuIconShape.Frame(icon, .5, default), ray => Assert.True(double.IsFinite(ray.X) && double.IsFinite(ray.Y)));
        var still = MenuIconShape.Frame(icon, 1, new SignLife(0, 1))[^1];
        var moved = MenuIconShape.Frame(icon, 1, new SignLife(.25, 1))[^1];
        Assert.True(Math.Abs(still.X - moved.X) + Math.Abs(still.Y - moved.Y) > .5, "the tail runs around the ring");
    }

    [Fact]
    public void RecordHasTwoTangentRingsAndCenterTail()
    {
        var strokes = MenuIconShape.Strokes(MenuIcon.Record);
        for (var i = 0; i < 24; i++)
        {
            var ray = strokes[i];
            var (angle, radius, half) = i < 8
                ? (Math.Tau * i / 8, 0.2 / JsRing, 0.09 / JsRing)
                : (Math.Tau * (i - 8) / 16, 0.44 / JsRing, 0.1 / JsRing);
            Assert.Equal(radius, Math.Sqrt(ray.X * ray.X + ray.Y * ray.Y), 9);
            Assert.Equal(angle, ray.Angle, 9); // Tangent: the mock-up's a + π/2, measured from the vertical.
            Assert.Equal(half, ray.Half, 9);
        }
    }

    private static void CheckTail(MenuIcon icon, double x, double y, double angle, double half)
    {
        var tail = MenuIconShape.Strokes(icon)[^1];
        Assert.Equal(x / JsRing, tail.X, 9);
        Assert.Equal(y / JsRing, tail.Y, 9);
        Assert.Equal(angle - Math.PI / 2, tail.Angle, 9); // Angles in the mock-up start from the vertical.
        Assert.Equal(half / JsRing, tail.Half, 9);
    }

    [Fact]
    public void LinesOfTheListLieFlat()
    {
        // In the mock-up the list lines are strokes with a = π/2: here that is angle 0, along the x axis.
        var flat = MenuIconShape.Strokes(MenuIcon.Records).Count(s => Math.Abs(Math.Sin(s.Angle)) < .01);
        Assert.True(flat >= 24, $"only {flat} strokes lie flat");
    }
}
