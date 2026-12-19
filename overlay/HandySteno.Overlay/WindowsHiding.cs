namespace HandySteno.Overlay;

/// <summary>Which windows of the program are on the screen, not minimized.</summary>
internal readonly record struct ShownWindows(bool Call, bool Records, bool Video)
{
    public bool Any => Call || Records || Video;
}

/// <summary>Hiding every window at once and bringing back the same ones.</summary>
internal static class WindowsHiding
{
    /// <summary>A call that goes on always comes back. With nothing to return the list of recordings opens.</summary>
    public static ShownWindows Return(ShownWindows hidden, bool busy)
    {
        var back = hidden with { Call = hidden.Call || busy };
        return back.Call || back.Records ? back : back with { Records = true };
    }

    /// <summary>A second launch: windows on the screen just rise, hidden ones come back.</summary>
    public static ShownWindows Raise(ShownWindows now, ShownWindows hidden, bool busy) =>
        now.Any ? now with { Call = now.Call || busy } : Return(hidden, busy);
}
