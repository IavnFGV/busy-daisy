using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class UpdateBusyTests
{
    [Theory]
    [InlineData(Phase.Loading)]
    [InlineData(Phase.Live)]
    [InlineData(Phase.Saving)]
    [InlineData(Phase.SaveFailed)]
    public void RecordingOrSavingTheCallMakesUpdateBusy(Phase phase) =>
        Assert.True(UpdateWork.Busy(false, false, false, false, phase, false, null));

    [Fact]
    public void IdleOrDoneCallAloneDoesNotBlockUpdate()
    {
        Assert.False(UpdateWork.Busy(false, false, false, false, Phase.Idle, false, null));
        Assert.False(UpdateWork.Busy(false, false, false, false, Phase.Done, false, null));
    }

    [Fact]
    public void ActiveFileMakesUpdateBusy() =>
        Assert.True(UpdateWork.Busy(false, false, false, false, Phase.Done, true, null));

    [Theory]
    [InlineData("updating")]
    [InlineData("finishing")]
    [InlineData("retrying")]
    public void FinalMinutesMakeUpdateBusy(string state) =>
        Assert.True(UpdateWork.Busy(false, false, false, false, Phase.Done, false, state));

    [Theory]
    [InlineData("done")]
    [InlineData("waiting")]
    [InlineData("failed")]
    [InlineData(null)]
    public void SettledMinutesDoNotBlockUpdate(string? state) =>
        Assert.False(UpdateWork.Busy(false, false, false, false, Phase.Done, false, state));

    [Fact]
    public void EitherWindowOrWaitingRequestMakesUpdateBusy()
    {
        Assert.True(UpdateWork.Busy(true, false, false, false, Phase.Idle, false, null));
        Assert.True(UpdateWork.Busy(false, true, false, false, Phase.Idle, false, null));
        Assert.True(UpdateWork.Busy(false, false, true, false, Phase.Idle, false, null));
        Assert.True(UpdateWork.Busy(false, false, false, true, Phase.Idle, false, null));
    }

    [Fact]
    public void BrowserIsNotOfferedWhileInstalling()
    {
        Assert.True(UpdateWork.OffersBrowser(true, true, false));
        Assert.False(UpdateWork.OffersBrowser(true, true, true));
        Assert.False(UpdateWork.OffersBrowser(true, false, false));
        // Then the main button itself opens the browser.
        Assert.False(UpdateWork.OffersBrowser(false, true, false));
    }
}
