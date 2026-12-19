using HandySteno.Client;
using HandySteno.Overlay;
using Xunit;

namespace HandySteno.Tests;

public class RecordDeleteTests
{
    private static SavedCall Call(string id, string? kind = null, string? project = null) =>
        new(id, DateTime.Now, 60, 0, false, false, null, null, Kind: kind, Project: project);

    [Fact]
    public void OfferedOnlyForASavedRecordNotBusyNotProject()
    {
        Assert.True(RecordDelete.Offered(true, "a", false, false, false));
        Assert.False(RecordDelete.Offered(false, "a", false, false, false));
        Assert.False(RecordDelete.Offered(true, null, false, false, false));
        Assert.False(RecordDelete.Offered(true, "a", true, false, false));
        Assert.False(RecordDelete.Offered(true, "a", false, true, false));
        Assert.False(RecordDelete.Offered(true, "a", false, false, true));
    }

    [Fact]
    public void RowRulesAreMirrored()
    {
        Assert.True(RecordDelete.Allowed(Call("a"), null, false, false));
        Assert.False(RecordDelete.Allowed(Call("a"), "a", false, false));
        Assert.False(RecordDelete.Allowed(Call("a", Kinds.Project), null, false, false));
        Assert.False(RecordDelete.Allowed(Call("a", project: "p"), null, false, false));
        Assert.False(RecordDelete.Allowed(Call("a"), null, true, false));
        Assert.False(RecordDelete.Allowed(Call("a"), null, false, true));
    }
}
