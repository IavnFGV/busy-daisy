using System.Runtime.CompilerServices;
using BusyGarden.Motion.Data;
using Xunit;

namespace HandySteno.Tests;

public class IconsTests
{
    [Fact]
    public void OwnIconsFitTheLibrary()
    {
        var own = Icons.Register(File.ReadAllText(Path.Combine(Here(), "..", "HandySteno.Overlay", "icons.json")));
        Assert.Equal(["camera", "mic", "minutes", "people", "phone", "project", "record", "records", "show-call", "sound"], own.Select(icon => icon.Id).Order(StringComparer.Ordinal));
        Assert.All(own, icon => Assert.False(string.IsNullOrEmpty(icon.English)));
    }

    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
