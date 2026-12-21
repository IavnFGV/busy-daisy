namespace HandySteno.Overlay;

internal sealed record PaletteColors(uint Accent, uint OnAccent, uint Tint, uint Others, uint AccentText)
{
    public PaletteColors(uint accent, uint onAccent, uint tint, uint others)
        : this(accent, onAccent, tint, others, accent) { }
}

internal sealed record Palette(string Id, string Name, PaletteColors Light, PaletteColors Dark, uint IconFirst, uint IconSecond)
{
    public PaletteColors In(bool dark) => dark ? Dark : Light;

    /// <summary>The soft colors of the dark theme fade at 24 px on a dark taskbar, so the icon has its own vivid pair there.</summary>
    public (uint First, uint Second) Icon(bool darkBar) => darkBar ? (IconFirst, IconSecond) : (Light.Accent, Light.Others);
}

internal static class Palettes
{
    public static IReadOnlyList<Palette> Choices { get; } =
    [
        new("ink", "Чернила", new(0xff2b46c4, 0xffffffff, 0x142b46c4, 0xff00808c),
            new(0xff9db0ff, 0xff0c1433, 0x249db0ff, 0xff63d6d6), 0xff6f8cff, 0xff1fe6e6),
        new("sea", "Морская волна", new(0xff006d66, 0xffffffff, 0x14006d66, 0xff46821e),
            new(0xff5fd6c5, 0xff04211e, 0x245fd6c5, 0xffb2dc6e), 0xff12e6c8, 0xffb4f03a),
        new("berry", "Малина", new(0xffad1457, 0xffffffff, 0x14ad1457, 0xff6e32aa),
            new(0xffff8fb8, 0xff33071a, 0x24ff8fb8, 0xffc8aaff), 0xffff4f93, 0xffb684ff),
        new("old", "Апельсин", new(0xffd63f00, 0xffffffff, 0x17ff4f00, 0xffad1f69, 0xffb53700),
            new(0xffff7a3d, 0xff1d0d04, 0x26ff7a3d, 0xffff9ccb), 0xffff6a1a, 0xffff6fb8),
    ];

    public static Palette Find(string? id) => Choices.FirstOrDefault(palette => palette.Id == id) ?? Choices[0];
}
