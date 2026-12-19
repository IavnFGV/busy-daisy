namespace HandySteno.Overlay;

/// <summary>
/// Where the keyboard goes next in the small menus: the moves wrap around and skip items that cannot
/// be chosen. The order is the one a person reads, from top to bottom.
/// </summary>
internal static class KeyboardGuide
{
    /// <summary>The first item that can be chosen, or -1 when there is none.</summary>
    internal static int First(IReadOnlyList<bool> enabled)
    {
        for (var i = 0; i < enabled.Count; i++)
            if (enabled[i]) return i;
        return -1;
    }

    /// <summary>The item after a move by <paramref name="step"/> places; -1 when nothing can be chosen.</summary>
    internal static int Move(int current, IReadOnlyList<bool> enabled, int step)
    {
        var count = enabled.Count;
        if (count == 0 || step == 0) return -1;
        var at = current;
        for (var tries = 0; tries < count; tries++)
        {
            at = at < 0 ? step > 0 ? 0 : count - 1 : (at + step + count) % count;
            if (enabled[at]) return at;
        }
        return -1;
    }
}
