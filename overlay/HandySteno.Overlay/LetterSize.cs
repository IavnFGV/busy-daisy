using System.Windows;
using System.Windows.Documents;

namespace HandySteno.Overlay;

/// <summary>Sizes of letters by name: PageSize, SectionSize, TextSize, NoteSize from data/type.json of Busy Garden.</summary>
internal static class LetterSize
{
    public static T Sized<T>(this T part, string name) where T : FrameworkElement
    {
        part.SetResourceReference(TextElement.FontSizeProperty, name);
        return part;
    }
}
