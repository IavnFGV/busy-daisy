using Xunit;
using HandySteno.Client;

namespace HandySteno.Tests;

public class TimelineViewTests
{
    private static TimelineView Hours(double hours) { var view = new TimelineView(); view.Use(hours * 3600); return view; }

    [Fact]
    public void ShortRecordingHasNothingToZoom()
    {
        var view = Hours(.9);
        view.Zoom(100, .5);
        view.Show(10, 20);
        view.Stretch(true, 1000);
        Assert.False(view.Offered);
        Assert.True(view.Whole);
    }

    [Fact]
    public void ZoomKeepsTheMomentUnderThePointer()
    {
        var view = Hours(4);
        view.Zoom(3600, .5);
        Assert.Equal(7200, view.Length);
        Assert.Equal(.25, (3600 - view.From) / view.Length, 6);
        for (int i = 0; i < 50; i++) view.Zoom(3600, .5);
        Assert.Equal(900, view.Length);
        for (int i = 0; i < 50; i++) view.Zoom(3600, 2);
        Assert.True(view.Whole);
        Assert.Equal(0, view.From);
    }

    [Fact]
    public void ViewNeverLeavesTheRecording()
    {
        var view = Hours(2);
        view.Show(7000, 9000);
        Assert.Equal(7200, view.To);
        view.MoveTo(-50);
        Assert.Equal(0, view.From);
        view.MoveTo(90000);
        Assert.Equal(7200, view.To);
        view.Show(5000, 5001);
        Assert.Equal((4775.5, 450), (view.From, view.Length));
    }

    [Fact]
    public void EdgesStretchAlone()
    {
        var view = Hours(4);
        view.Show(3600, 7200);
        view.Stretch(true, 1800);
        Assert.Equal((1800, 7200), (view.From, view.To));
        view.Stretch(false, 0);
        Assert.Equal((1800, 2700), (view.From, view.To));
        view.Stretch(true, 90000);
        Assert.Equal(2700, view.To);
        Assert.Equal(900, view.Length);
    }

    [Fact]
    public void PlayingTakesTheViewAlongUnlessThePersonLooksElsewhere()
    {
        var view = Hours(4);
        view.Show(0, 3600);
        Assert.False(view.Follow(10, 10.1));
        Assert.True(view.Follow(3599.95, 3600.05));
        Assert.Equal(3600.05 - 360, view.From, 6);
        view.MoveTo(9000);
        Assert.False(view.Follow(3700, 3700.1));
        Assert.Equal(9000, view.From);
        // A jump is a wish to see the new place.
        Assert.True(view.Follow(3700, 500));
        Assert.InRange(500, view.From, view.To);
    }
}
