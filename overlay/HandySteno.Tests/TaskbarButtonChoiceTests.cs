using System.Drawing;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class TaskbarButtonChoiceTests
{
    private static readonly Rectangle Screen = new(0, 0, 1920, 1080);
    private static readonly Rectangle Cursor = new(100, 1050, 24, 24);

    [Fact]
    public void FoundButtonWins() =>
        Assert.Equal(new Rectangle(200, 1040, 48, 40), TaskbarButtonChoice.Pick(new Rectangle(200, 1040, 48, 40), Screen, Cursor));

    [Fact]
    public void MissingButtonFallsBackToCursor() => Assert.Equal(Cursor, TaskbarButtonChoice.Pick(null, Screen, Cursor));

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(200, 1040, 0, 40)]
    [InlineData(1900, 1040, 48, 40)]
    [InlineData(-60, 1040, 48, 40)]
    [InlineData(0, 0, 1920, 1080)]
    public void BadButtonFallsBackToCursor(int x, int y, int w, int h) =>
        Assert.Equal(Cursor, TaskbarButtonChoice.Pick(new Rectangle(x, y, w, h), Screen, Cursor));

    [Fact]
    public void NothingAtAllGivesNothing() => Assert.Null(TaskbarButtonChoice.Pick(null, Screen, null));
}
