using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class KeyboardTests
{
    [Fact]
    public void TheMenuFocusesItsFirstActionThatIsOpen()
    {
        Assert.Equal(1, KeyboardGuide.First([false, true, true]));
        Assert.Equal(0, KeyboardGuide.First([true, false]));
        Assert.Equal(-1, KeyboardGuide.First([false, false]));
        Assert.Equal(-1, KeyboardGuide.First([]));
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(1, 1, 2)]
    [InlineData(2, 1, 0)]
    [InlineData(0, -1, 2)]
    [InlineData(2, -1, 1)]
    [InlineData(-1, 1, 0)]
    [InlineData(-1, -1, 2)]
    public void ArrowsMoveAndWrapAround(int current, int step, int expected) =>
        Assert.Equal(expected, KeyboardGuide.Move(current, [true, true, true], step));

    [Fact]
    public void DisabledItemsAreSkipped()
    {
        Assert.Equal(2, KeyboardGuide.Move(0, [true, false, true], 1));
        Assert.Equal(0, KeyboardGuide.Move(2, [true, false, true], 1));
        Assert.Equal(2, KeyboardGuide.Move(0, [true, false, true], -1));
        Assert.Equal(0, KeyboardGuide.Move(-1, [true, false, true], 1));
        Assert.Equal(2, KeyboardGuide.Move(-1, [true, false, true], -1));
    }

    [Fact]
    public void NothingOpenKeepsTheKeyboardWhereItIs()
    {
        Assert.Equal(-1, KeyboardGuide.Move(0, [false, false], 1));
        Assert.Equal(-1, KeyboardGuide.Move(0, [false, false], -1));
        Assert.Equal(-1, KeyboardGuide.Move(0, [true, true], 0));
        Assert.Equal(-1, KeyboardGuide.Move(-1, [], 1));
    }
}
