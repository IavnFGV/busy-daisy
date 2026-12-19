using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class CardMorphTests
{
    [Fact]
    public void StartsAsTheButtonAndEndsAsTheWholeCard()
    {
        var from = CardMorph.Into(-300, 40, 140, 30, 280, 300);
        Assert.Equal(new CardMorph(.5, .1, -300, 40), from.At(0));
        Assert.Equal(CardMorph.Whole, from.At(1));
    }

    [Fact]
    public void HalfwayIsBetween()
    {
        var half = CardMorph.Into(100, 60, 140, 30, 280, 300).At(.5);
        Assert.Equal(.75, half.ScaleX, 6);
        Assert.Equal(.55, half.ScaleY, 6);
        Assert.Equal(50, half.X, 6);
        Assert.Equal(30, half.Y, 6);
    }

    [Fact]
    public void BadSizesGiveTheWholeCard()
    {
        Assert.Equal(CardMorph.Whole, CardMorph.Into(5, 5, 10, 10, 0, 300));
        Assert.Equal(CardMorph.Whole, CardMorph.Into(5, 5, 10, 10, 280, 0).At(0));
    }

    [Fact]
    public void ZeroSizeButtonStaysVisible()
    {
        Assert.True(CardMorph.Into(0, 0, 0, 0, 280, 300).ScaleX > 0);
    }
}
