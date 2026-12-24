using BusyGarden.Motion.Data;

namespace HandySteno.Overlay;

/// <summary>The colors belong to Busy Garden; here is only the choice of the user.</summary>
internal static class Palettes
{
    public static IReadOnlyList<ColorPair> Choices => Colors.Current.Pairs;

    public static ColorPair Find(string? id) => Choices.FirstOrDefault(pair => pair.Id == id) ?? Choices[0];
}
