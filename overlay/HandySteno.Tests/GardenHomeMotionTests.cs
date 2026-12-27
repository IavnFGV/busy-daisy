using HandySteno.Motion;
﻿using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class GardenHomeMotionTests
{
    [Fact]
    public void WaitingAndDisabledStayAtHome()
    {
        Assert.Equal(new GardenHomeFrame(GardenHomePlace.Home, 1, 0), GardenHomeMotion.At(new("HM", "дома.ждёт", 1, 0, null)));
        Assert.Equal(new GardenHomeFrame(GardenHomePlace.Home, 0, 0), GardenHomeMotion.At(new("HM", "итог", 1, 0, null)));
    }

    [Fact]
    public void DepartureFoldsThenFliesThenWorks()
    {
        var folding = GardenHomeMotion.At(new("HM", "складывается", .5, 0, null));
        Assert.Equal(GardenHomePlace.Leaving, folding.Place);
        Assert.Equal(.5, folding.Fold, 6);
        Assert.False(folding.Away);
        var flying = GardenHomeMotion.At(new("HM", "летит", .5, 0, null));
        Assert.True(flying.Away);
        Assert.InRange(flying.Flight, .01, .99);
        var working = GardenHomeMotion.At(new("HM", "работает", 1, 0, null));
        Assert.Equal(GardenHomePlace.Scene, working.Place);
        Assert.True(working.Away);
    }

    [Fact]
    public void ReturnFliesThenUnfoldsAtHome()
    {
        var flying = GardenHomeMotion.At(new("HM", "возвращается", .5, 0, null));
        Assert.Equal(GardenHomePlace.Returning, flying.Place);
        Assert.True(flying.Away);
        var unfolding = GardenHomeMotion.At(new("HM", "разворачивается", .5, 0, null));
        Assert.False(unfolding.Away);
        Assert.Equal(.5, unfolding.Fold, 6);
        Assert.Equal(GardenHomePlace.Home, GardenHomeMotion.At(new("HM", "итог", 1, 0, null)).Place);
    }
}
