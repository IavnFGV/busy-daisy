using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class GardenHomeMotionTests
{
    [Fact]
    public void WaitingAndDisabledStayAtHome()
    {
        Assert.Equal(new GardenHomeFrame(GardenHomePlace.Home, 1, 0), GardenHomeMotion.At(true, true, -1, -1));
        Assert.Equal(new GardenHomeFrame(GardenHomePlace.Home, 0, 0), GardenHomeMotion.At(false, true, .5, -1));
    }

    [Fact]
    public void DepartureFoldsThenFliesThenWorks()
    {
        var folding = GardenHomeMotion.At(true, false, .15, -1);
        Assert.Equal(GardenHomePlace.Leaving, folding.Place);
        Assert.Equal(.5, folding.Fold, 6);
        Assert.False(folding.Away);
        var flying = GardenHomeMotion.At(true, false, .5, -1);
        Assert.True(flying.Away);
        Assert.InRange(flying.Flight, .01, .99);
        var working = GardenHomeMotion.At(true, false, 1, -1);
        Assert.Equal(GardenHomePlace.Scene, working.Place);
        Assert.True(working.Away);
    }

    [Fact]
    public void ReturnFliesThenUnfoldsAtHome()
    {
        var flying = GardenHomeMotion.At(true, false, 10, .2);
        Assert.Equal(GardenHomePlace.Returning, flying.Place);
        Assert.True(flying.Away);
        var unfolding = GardenHomeMotion.At(true, false, 10, .6);
        Assert.False(unfolding.Away);
        Assert.Equal(.5, unfolding.Fold, 6);
        Assert.Equal(GardenHomePlace.Home, GardenHomeMotion.At(true, false, 10, .75).Place);
    }
}
