using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

/// <summary>The screen reader hears a status only when the news changed, never on every tick.</summary>
public sealed class AnnounceTests
{
    [Fact]
    public void FirstTextIsNews()
    {
        Assert.True(AnnounceText.Fresh("Идёт запись", null));
        Assert.True(AnnounceText.Fresh("Идёт запись", ""));
        Assert.True(AnnounceText.Fresh("Идёт запись", "Сохранено"));
    }

    [Fact]
    public void SameTextIsToldOnce()
    {
        Assert.False(AnnounceText.Fresh("Идёт запись", "Идёт запись"));
        Assert.False(AnnounceText.Fresh("", ""));
        Assert.False(AnnounceText.Fresh(null, ""));
        Assert.False(AnnounceText.Fresh("", null));
    }

    [Fact]
    public void ChangedTextIsNewsAgain()
    {
        Assert.True(AnnounceText.Fresh("Сохранено", "Идёт запись"));
        Assert.True(AnnounceText.Fresh("", "Сохранено"));
        Assert.True(AnnounceText.Fresh("Ошибка сохранения", "Сохранено"));
    }
}
