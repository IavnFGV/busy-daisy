using System.IO;
using System.Windows;

namespace HandySteno.Overlay;

/// <summary>--recordings --new-file-check --shots folder: a file being recognized shows the player and its heroes, no bars.</summary>
internal sealed partial class RecordingsDemo
{
    private async Task CheckNewFile()
    {
        const string id = "20000000-vitrina";
        const double length = 100;
        Directory.CreateDirectory(shots!);
        var player = window.Player;
        var seq = 0;
        async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(30); }
        void Work(string job, string state, double? at = null, object? add = null) => core.Say(new { type = "work",
            work = new { call = id, job, state, reason = (string?)null, queue = 0, at_s = at, duration_s = length, seq = ++seq, add } });
        void Shot(string name) { window.UpdateLayout(); DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}.png")); }
        double[] Loud(int from, int count) => Enumerable.Range(from, count).Select(i => .25 + .6 * Math.Abs(Math.Sin(i * .173) * Math.Cos(i * .061))).ToArray();

        // The heroes need the motion, and a server has it switched off.
        RayMotion.Current.User = RayMotion.Current.System = true;
        bareLoudness = id;
        window.Width = 900;
        window.Open(calls: true);
        await Task.Delay(300);
        // The work has begun before the recording is opened.
        Work("loudness", "working", 30, new { loudness = new { from = 0, values = Loud(0, 300) } });
        Work("text", "queued");
        Work("speakers", "queued");
        window.CallsPage.OpenRow(id);
        await Until(() => client.Id == id && player.IsVisible && player.WhoButton.IsVisible);
        CheckReading(player.IsVisible && player.TextButton.IsVisible && player.WhoButton.IsVisible, "У нового файла сразу плеер с тремя кнопками");
        await Task.Delay(300);
        Shot("new-0");
        await Task.Delay(1800);
        CheckReading(player.Garden.HeroesOut, "Трактор вышел на шкалу");
        CheckReading(player.TextText.Text == Speech.Text("common.waiting") && player.WhoText.Text == Speech.Text("common.waiting"), "Кто ещё не начал, тот ждёт");
        Shot("new-1");
        Work("loudness", "working", 100, new { loudness = new { from = 300, values = Loud(300, 700) } });
        Work("loudness", "done", 100);
        for (var at = 5; at <= 40; at += 5) { Work("text", "working", at); await Task.Delay(500); }
        CheckReading(player.TextText.Text == "40 %", "Ромашка в «Тексте» показывает долю");
        CheckReading(player.Silence.Text.StartsWith(Speech.Text("player.left")), "Под шкалой видно, сколько осталось");
        Shot("new-2");
        Work("text", "done", 100);
        Work("speakers", "working", 40, new { speakers = new object[] {
            new { start_s = 0, end_s = 20, speaker = 1, sign = "sure" }, new { start_s = 20, end_s = 40, speaker = 2, sign = "sure" } } });
        await Task.Delay(2600);
        CheckReading(player.WhoText.Text == "40 %", "Ромашка в «Кто говорит» показывает долю");
        Shot("new-3");
        window.Width = window.MinWidth;
        await Task.Delay(200);
        CheckReading(player.SpeedButton.TranslatePoint(new(player.SpeedButton.ActualWidth, 0), player).X <= player.ActualWidth + .5
            && player.WhoButton.TranslatePoint(new(player.WhoButton.ActualWidth, 0), player).X <= player.TotalText.TranslatePoint(new(0, 0), player).X, "Три кнопки помещаются в узком окне");
        Shot("new-narrow");
        window.Width = 900;
        Work("speakers", "done", 100);
        for (var i = 0; i < 7; i++) { await Task.Delay(700); Shot($"end-{i}"); }
        Finish(id);
        await Until(() => player.TextText.Text == Speech.Text("common.text") && client.File is { State: "done" });
        await Task.Delay(1500);
        CheckReading(player.TextText.Text == Speech.Text("common.text") && !player.Garden.HeroesOut && player.Silence.Text == "", "Готово: герои дома, лишнего нет");
        Shot("new-ready");
    }

    private string? bareLoudness;
}
