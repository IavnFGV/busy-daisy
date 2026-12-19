namespace HandySteno.Overlay;

/// <summary>A window card shrunk into a rect (a button) and back: scale and shift around the card's top-left corner.</summary>
internal readonly record struct CardMorph(double ScaleX, double ScaleY, double X, double Y)
{
    internal static readonly CardMorph Whole = new(1, 1, 0, 0);

    /// <summary>The card of the given size, in its own coordinates, drawn over the rect <c>(x, y, width, height)</c> of the same space.</summary>
    internal static CardMorph Into(double x, double y, double width, double height, double cardWidth, double cardHeight) =>
        cardWidth <= 0 || cardHeight <= 0
            ? Whole
            : new CardMorph(Math.Max(width, 1) / cardWidth, Math.Max(height, 1) / cardHeight, x, y);

    /// <summary>0 is this shape, 1 is the whole card.</summary>
    internal CardMorph At(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new(ScaleX + (1 - ScaleX) * t, ScaleY + (1 - ScaleY) * t, X * (1 - t), Y * (1 - t));
    }
}
