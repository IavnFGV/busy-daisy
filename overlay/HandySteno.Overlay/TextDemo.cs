using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>--recordings --text-check --shots folder: the button «Текст» and its window.</summary>
internal sealed partial class RecordingsDemo
{
    private bool? gaps;

    private async Task CheckText()
    {
        Directory.CreateDirectory(shots!);
        async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(30); await Task.Delay(150); }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found) yield return found;
                foreach (var deep in All<T>(child)) yield return deep;
            }
        }
        var player = window.Player;
        void Shot(string name)
        {
            window.UpdateLayout();
            DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}.png"));
            if (player.Words is { } text) DemoSnapshot.Save(text, Path.Combine(shots!, $"{name}-text.png"));
        }
        (gaps, split) = (true, true);
        window.Width = 900;
        window.Open(calls: true);
        await Task.Delay(300);
        window.CallsPage.OpenRow(Unsplit);
        await Until(() => client.Id == Unsplit && player.IsVisible);
        await FinishPlayerFlight();
        await Task.Delay(1200);
        CheckReading(player.TextButton.IsVisible && player.TextText.Text == "Текст", "Кнопка «Текст» есть у готовой записи");
        for (var i = 0; i < 8; i++)
        {
            player.TextSign.ShowForShot(.01 + i * TextGlyph.WriteSeconds / 8);
            DemoSnapshot.Save(window, Path.Combine(shots!, $"write-{i}.png"));
        }
        player.TextSign.ShowForShot(0);
        commands.Clear();
        Click(player.TextButton);
        await Until(() => player.Words != null);
        var words = player.Words!;
        CheckReading(words.StateText.Text == "Не распознано: 2 места" && commands.Count == 0, "Окошко называет непонятные места и ничего не запускает");
        Shot("gaps");
        Click(All<Button>(words.Places).Last(button => (string)button.Content == "Показать"));
        await Task.Delay(400);
        Shot("shown");
        CheckReading(All<Button>(words.Places).Count(button => (string)button.Content == "Показать") == 2, "У каждого места есть «Показать»");
        var path = Path.Combine(shots!, "saved.txt");
        words.SaveTo(path);
        await Until(() => (string)words.SaveButton.Content == "Сохранено");
        CheckReading(File.ReadAllText(path).Contains("[не распознано]"), "Текст сохранён в файл, непонятое в нём отмечено");
        Click(player.WhoButton);
        await Until(() => player.Words == null);
        CheckReading(player.Words == null, "«Кто говорит» закрывает окошко «Текст»");
        player.People?.Close();
        gaps = false;
        core.Say(new { type = "session_started", session = Session(Unsplit) });
        await Task.Delay(500);
        Click(player.TextButton);
        await Until(() => player.Words != null);
        CheckReading(player.Words!.StateText.Text == "Распознано всё", "Без непонятных мест окошко говорит «Распознано всё»");
        Shot("all");
        Click(player.TextButton);
        await Until(() => player.Words == null);
        CheckReading(player.Words == null, "Следующее нажатие закрывает окошко");
        window.Width = window.MinWidth;
        await Task.Delay(250);
        Shot("narrow");
        CheckReading(player.SpeedButton.TranslatePoint(new(player.SpeedButton.ActualWidth, 0), player).X <= player.ActualWidth + .5, "Три кнопки помещаются в узком окне");
    }
}
