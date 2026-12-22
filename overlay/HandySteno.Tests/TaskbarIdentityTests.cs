using System.Text;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public sealed class TaskbarIdentityTests
{
    private static byte[] Link(string text, bool wide) => [1, 0, 7, .. (wide ? Encoding.Unicode : Encoding.Latin1).GetBytes(text), 0, 3];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OldPinKeepsTheProgramKnownByItsPath(bool wide) =>
        Assert.True(TaskbarIdentity.PinnedByPath([Link(@"C:\Other\mail.exe", wide), Link(@"D:\Programs\HandySteno\app\handysteno.exe", wide)]));

    [Fact]
    public void OtherPinsAndPinsWithTheIdentityDoNotMatter()
    {
        Assert.False(TaskbarIdentity.PinnedByPath([]));
        Assert.False(TaskbarIdentity.PinnedByPath([Link(@"C:\Other\mail.exe", true)]));
        Assert.False(TaskbarIdentity.PinnedByPath([[.. Link(@"D:\app\HandySteno.exe", false), .. Link(TaskbarIdentity.Id, true)]]));
    }
}
