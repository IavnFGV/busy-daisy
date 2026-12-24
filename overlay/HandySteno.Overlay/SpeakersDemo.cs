using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>--recordings --speakers-check --shots folder: the button «Кто говорит» and its window.</summary>
internal sealed partial class RecordingsDemo
{
    private bool slowVoices;
    private string? listened;
    private readonly List<string> commands = [];

    private async Task CheckSpeakers()
    {
        Directory.CreateDirectory(shots!);
        async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(30); await Task.Delay(150); }
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Work(string state, double? at, double[]? starts = null, string? why = null) => core.Say(new { type = "work", work = new { call = Unsplit, job = "speakers", state, reason = why, queue = 0, at_s = at, duration_s = 95.0, seq = ++voicesSeq,
            add = starts == null ? null : new { speakers = starts.Select((s, i) => new { start_s = s, end_s = s + 10, speaker = i % 2 + 1, sign = "sure" }).ToArray() } } });
        var player = window.Player;
        window.Width = 900;
        window.Open(calls: true);
        await Task.Delay(300);
        window.CallsPage.OpenRow(Unsplit);
        await Until(() => client.Id == Unsplit && player.IsVisible);
        await FinishPlayerFlight();
        void Shot(string name)
        {
            window.UpdateLayout();
            DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}.png"));
            if (player.People is { } list) DemoSnapshot.Save(list, Path.Combine(shots!, $"{name}-list.png"));
        }

        slowVoices = true;
        CheckReading(player.WhoButton.IsVisible && (string)player.WhoButton.ToolTip == Speech.Text("common.work-out-who-speaks"), "Кнопка предлагает разобрать голоса");
        await Task.Delay(900);
        Shot("ready");
        Click(player.WhoButton);
        await Until(() => listened != null);
        CheckReading(listened == Unsplit && player.People == null, "Первое нажатие запускает разбор, окошка нет");
        listened = null;
        Work("queued", null);
        await Until(() => player.WhoText.Text == Speech.Text("common.waiting"));
        Work("working", 0);
        var way = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (at, n) in new[] { 150, 400, 600, 800, 1000, 1300 }.Select((at, n) => (at, n)))
        {
            await Task.Delay(Math.Max(1, at - (int)way.ElapsedMilliseconds));
            DemoSnapshot.Save(window, Path.Combine(shots!, $"out-{n}.png"));
        }
        Work("working", 40, [0, 10, 20, 30]);
        await Until(() => player.WhoText.Text == "42 %");
        await Task.Delay(1500);
        CheckReading(player.WhoText.Text == "42 %", "Ромашка в кнопке показывает долю");
        CheckReading(player.IsVisible && player.TextText.Text == Speech.Text("common.text"), "Плеер готовой записи остаётся");
        Click(player.WhoButton);
        await Until(() => player.People != null);
        CheckReading(player.People != null && listened == null, "Второе нажатие открывает окошко и ничего не запускает");
        Shot("working");
        Click(player.People!.StopButton);
        await Until(() => commands.Any(text => text.Contains("pause_file")));
        Work("skipped", 40, why: "stopped");
        await Until(() => player.WhoText.Text == Speech.Text("common.who-speaks"));
        CheckReading(commands.Any(text => text.Contains("pause_file")) && player.Garden.Status == "", "«Стоп» останавливает разбор, лишних слов под шкалой нет");
        commands.Clear();
        await Task.Delay(1600);
        Work("working", 40);
        await Task.Delay(1500);
        Work("done", 95);
        way.Restart();
        foreach (var (at, n) in new[] { 100, 250, 400, 600, 750, 950 }.Select((at, n) => (at, n)))
        {
            await Task.Delay(Math.Max(1, at - (int)way.ElapsedMilliseconds));
            DemoSnapshot.Save(window, Path.Combine(shots!, $"back-{n}.png"));
        }
        split = true;
        core.Say(new { type = "session_started", session = Session(Unsplit) });
        await Until(() => client.Speakers.Count == 3);
        await Task.Delay(900);
        CheckReading(player.WhoText.Text == Speech.Text("common.who-speaks") && player.People != null, "Работа кончилась, окошко с людьми осталось");
        Shot("people");
        foreach (var width in new[] { (int)window.MinWidth })
        {
            window.Width = width;
            await Task.Delay(250);
            Shot("people-narrow");
            CheckReading(player.WhoButton.IsVisible && player.SpeedButton.TranslatePoint(new(player.SpeedButton.ActualWidth, 0), player).X <= player.ActualWidth + .5, $"Кнопки помещаются в {width}");
        }
        window.Width = 900;
        await Task.Delay(250);
        IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found) yield return found;
                foreach (var deep in All<T>(child)) yield return deep;
            }
        }
        var names = All<TextBox>(player.People!).ToArray();
        CheckReading(names.Length == 3, "Три имени можно изменить");
        names[0].Focus();
        names[0].Text = "Ольга Примерова";
        names[1].Focus();
        await Until(() => commands.Count > 0);
        CheckReading(commands.Any(text => text.Contains("rename_speaker")), "Новое имя сохраняется, когда уходишь из поля");
        Click(player.WhoButton);
        await Until(() => player.People == null);
        CheckReading(player.People == null, "Следующее нажатие закрывает окошко");
        for (var i = 0; i < 6; i++)
        {
            player.WhoSign.ShowForShot(i * DanceShape.Seconds / 12);
            DemoSnapshot.Save(window, Path.Combine(shots!, $"dance-{i}.png"));
        }
        Click(player.WhoButton);
        await Until(() => player.People != null);
        window.Open(calls: true);
        await Until(() => player.People == null);
        CheckReading(player.People == null, "Список записей открыт, окошко закрылось вместе с записью");
    }

    private int voicesSeq;
}
