using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace HandySteno.Overlay;

internal sealed partial class RecordingsDemo
{
    private void CheckReading(bool passed, string name)
    {
        log.AppendLine($"{name}: {(passed ? "да" : "НЕТ")}");
        if (!passed) throw new InvalidOperationException(name);
    }

    /// <summary>The longest piece of a phrase between its values, for a check that does not know the values.</summary>
    private static string Fixed(string key) => Speech.Text(key, "\0").Split('\0').MaxBy(piece => piece.Length)!.Trim();

    private async Task CheckReadingSearch()
    {
        CheckReading(window.SearchCount.Text == Speech.Text("common.of", 1, 3), "Поиск по трём записям проекта");
        window.SearchBox.Focus();
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Enter)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        var first = client.Feed.First(row => row.Part.Text.Contains("карты"));
        CheckReading(Math.Abs(listening.Position - first.Start) < .01 && !listening.Playing, "Enter переносит к найденной фразе без запуска звука");
        window.Feed.NextSearch(1);
        await Task.Delay(100);
        CheckReading(window.SearchCount.Text == Speech.Text("common.of", 2, 3), "Следующее совпадение");
        window.Feed.NextSearch(-1);
        window.Feed.NextSearch(-1);
        await Task.Delay(150);
        CheckReading(window.SearchCount.Text == Speech.Text("common.of", 3, 3), "Предыдущее совпадение с переходом через начало");
        var target = client.Feed.Last(row => row.Part.Text.Contains("карты"));
        var link = SearchLinks(window.Feed).LastOrDefault();
        CheckReading(link != null, "Виртуализированная найденная фраза видна");
        link!.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        await Task.Delay(100);
        CheckReading(Math.Abs(listening.Position - target.Start) < .01, "Щелчок по фразе: время с учётом записи проекта");
        CheckReading(!listening.Playing, "Поиск и щелчок сами не запускают звук");
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        CheckReading(window.SearchBar.Visibility == Visibility.Collapsed && !SearchLinks(window.Feed).Any(), "Esc закрывает поиск и снимает подсветку");
        window.FindConversation("нет такой фразы");
        CheckReading(window.SearchCount.Text == Speech.Text("minutes.not-found"), "Нет совпадений");
        window.FindConversation("карт");
    }

    private static IEnumerable<Hyperlink> SearchLinks(DependencyObject parent)
    {
        if (parent is TextBlock { Name: "Words" } text)
            foreach (var link in text.Inlines.OfType<Hyperlink>()) yield return link;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var link in SearchLinks(VisualTreeHelper.GetChild(parent, i))) yield return link;
    }

    private void CheckPlayerKeys()
    {
        void Press(Key key) => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(window), Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

        listening.Go(22);
        window.TitleButton.Focus();
        Press(Key.Right);
        CheckReading(Math.Abs(listening.Position - 27) < .01, "Стрелка вправо перематывает на 5 секунд");
        Press(Key.Left);
        CheckReading(Math.Abs(listening.Position - 22) < .01, "Стрелка влево перематывает на 5 секунд");
        window.FindConversation("карт");
        window.SearchBox.Focus();
        Press(Key.Right);
        Press(Key.Space);
        CheckReading(Math.Abs(listening.Position - 22) < .01 && !listening.Playing, "Клавиши в поле поиска не управляют звуком");
        Press(Key.Escape);
        Press(Key.Space);
        CheckReading(listening.Playing, "Пробел запускает звук");
        Press(Key.Space);
        CheckReading(!listening.Playing, "Пробел ставит звук на паузу");
        listening.Go(22);
    }
}
