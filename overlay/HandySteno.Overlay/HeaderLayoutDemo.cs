using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>What of the call window does not fit: buttons outside the header or over each other, and words that are cut.</summary>
internal static class HeaderLayout
{
    private const double Slack = 1.1; // Rounding to pixels.

    /// <param name="after">What stands before the buttons and must not be covered.</param>
    public static IEnumerable<string> Buttons(FrameworkElement header, FrameworkElement after)
    {
        var edge = Bounds(after, header).Right;
        foreach (var button in Parts<Button>(header).Where(Shown).OrderBy(button => Bounds(button, header).Left))
        {
            var (place, name) = (Bounds(button, header), button.Name);
            if (place.Left < edge - Slack) yield return $"{name} лежит на соседе: {place.Left:0.#} меньше {edge:0.#}";
            edge = place.Right;
            if (edge > header.ActualWidth + Slack) yield return $"{name} за краем шапки: {edge:0.#} из {header.ActualWidth:0.#}";
            if (VisualTreeHelper.GetChildrenCount(button) == 0 || button.Content is not FrameworkElement sign) continue;
            var inside = Bounds(sign, button);
            if (inside.Left < -Slack || inside.Right > button.ActualWidth + Slack) yield return $"{name}: значок шире кнопки";
        }
    }

    public static IEnumerable<string> Words(FrameworkElement part)
    {
        foreach (var text in Parts<TextBlock>(part).Where(text => Shown(text) && text.Text != ""))
        {
            var need = (text.TextWrapping == TextWrapping.NoWrap ? [text.Text] : text.Text.Split(' ')).Max(word => WidthOf(word, text));
            var room = double.PositiveInfinity;
            // A panel may be cut by the place it got, though the text in it knows nothing about that.
            for (FrameworkElement? at = text; at != null && at != part; at = VisualTreeHelper.GetParent(at) as FrameworkElement)
                room = Math.Min(room, System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(at).Width - at.Margin.Left - at.Margin.Right);
            if (need > room + Slack) yield return $"«{text.Text}» обрезано: нужно {need:0.#}, есть {room:0.#}";
        }
    }

    /// <summary>The corners of the words must stay away from the rays.</summary>
    public static IEnumerable<string> InRing(TextBlock words, VoiceRing ring)
    {
        var far = Math.Sqrt(words.ActualWidth * words.ActualWidth + words.ActualHeight * words.ActualHeight) / 2;
        if (far > ring.Hole) yield return $"«{words.Text}» касается кольца: {far:0.#} из {ring.Hole:0.#}";
    }

    private static bool Shown(UIElement part) => part.Visibility == Visibility.Visible && part.RenderSize.Width > 0;

    private static Rect Bounds(FrameworkElement part, FrameworkElement of) =>
        new(part.TranslatePoint(new Point(), of), part.RenderSize);

    private static double WidthOf(string word, TextBlock like)
    {
        var text = new TextBlock { Text = word, FontFamily = like.FontFamily, FontSize = like.FontSize, FontWeight = like.FontWeight };
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return text.DesiredSize.Width;
    }

    private static IEnumerable<T> Parts<T>(DependencyObject root) where T : UIElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            if (child is T found) yield return found;
            foreach (var deep in Parts<T>(child)) yield return deep;
        }
    }
}
