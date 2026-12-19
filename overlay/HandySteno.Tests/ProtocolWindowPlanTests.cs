using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class ProtocolWindowPlanTests
{
    [Fact]
    public void DefaultsLeaveRoomOnTheScreen()
    {
        var place = ProtocolWindowPlan.Place(null, 560, 530);
        Assert.Equal(520, place.Width);
        Assert.Equal(490, place.Height);
        Assert.True(double.IsNaN(place.Left));
        Assert.False(place.Maximized);
    }

    [Fact]
    public void RestoresSavedPlaceAndEnforcesMinimumSize()
    {
        var saved = new ProtocolPlace(-700, 80, 200, 220, true);
        Assert.Equal(saved with { Width = 340, Height = 320 }, ProtocolWindowPlan.Place(saved, 1920, 1080));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public void OnlyKeepsProtocolForItsOpenSavedRecord(bool same, bool page, bool past, bool expected) =>
        Assert.Equal(expected, ProtocolWindowPlan.KeepOpen(same, page, past));
}
