using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>--recordings --care-check --shots folder: damaged files and the question about lone sound (#303).</summary>
internal sealed partial class RecordingsDemo
{
    private const string Torn = "20000000-stend", Lone = "20000000-staroe";
    private static readonly bool careCheck = Environment.GetCommandLineArgs().Contains("--care-check");
    private bool settingsDamaged = careCheck, projectsDamaged = careCheck;
    private readonly List<string> waitingSound = careCheck ? [Lone, Torn] : [];

    private int soundQuestion = 1;

    private object? Waiting() => waitingSound.Count == 0 ? null : new { id = $"question-{soundQuestion}", items = waitingSound.Select(call => new { call, title = (string?)null, why = new { state = call == Torn ? "partial" : "unread", lost_after_s = new[] { 31.0 }, text_until_s = 62.0, sound_s = 94.0, phrases = 0 } }) };

    private bool CareCommand(string name, JsonElement args, int id, Action<object> say)
    {
        switch (name)
        {
            case "accept_settings":
                settingsDamaged = false;
                say(new { type = "recordings", recordings = new { folder = Recordings, @default = true, cloud = false, sound_days = 30 } });
                break;
            case "reset_projects":
                projectsDamaged = false;
                say(new { type = "calls", calls = Library(), projects_damaged = false });
                break;
            case "choose_sound":
                commands.Add(args.GetRawText());
                if (args.GetProperty("question").GetString() != $"question-{soundQuestion}")
                {
                    say(new { type = "reply", id, ok = false, error = new { code = "stale", message = "stale" } });
                    return true;
                }
                waitingSound.Clear();
                say(new { type = "sound_waiting", sound_waiting = Waiting() });
                break;
            default: return false;
        }
        say(new { type = "reply", id, ok = true, changed = true });
        return true;
    }

    private async Task CheckCare()
    {
        Directory.CreateDirectory(shots!);
        async Task Until(Func<bool> done) { for (var i = 0; i < 200 && !done(); i++) await Task.Delay(30); await Task.Delay(150); }
        void Shot(string name) { window.UpdateLayout(); DemoSnapshot.Save(window, Path.Combine(shots!, $"{name}.png")); }
        static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        bool Says(string key) => window.CareNote.IsVisible && window.CareText.Text.Contains(Fixed(key));
        Find(Torn)["unread"] = new { state = "partial", lost_after_s = new[] { 31.0 }, text_until_s = 62.0, sound_s = 94.0 };
        Find(Lone)["unread"] = new { state = "unread", lost_after_s = Array.Empty<double>(), text_until_s = (double?)null, sound_s = 3960.0 };
        window.Width = 900;
        window.Open(calls: true);
        await client.ListCallsAsync();
        await Until(() => Says("care.settings"));
        CheckReading(Says("care.settings") && window.CareYes.IsVisible && window.CareText.Text.Contains(Recordings), "Повреждённые настройки: сказано и названа папка");
        Shot("settings");
        Click(window.CareNo);
        await Until(() => Says("care.projects"));
        CheckReading(Says("care.projects") && !window.CareYes.IsVisible, "Повреждённые проекты: сказано, решает человек");
        Shot("projects");
        Click(window.CareNo);
        await Until(() => window.CareYes.IsVisible);
        CheckReading(window.CareText.Text.StartsWith(Speech.Many("care.sound", 2)) && window.CareText.ToolTip is string names && names.Split('\n').Length == 2, "Звук без текста: вопрос и названия записей");
        CheckReading(Shelf.State(client.Calls!.Single(call => call.Id == Torn)) == Speech.Text("care.row-partial")
            && Shelf.State(client.Calls!.Single(call => call.Id == Lone)) != "", "Неполная запись отличается в списке");
        Shot("sound");
        window.Width = window.MinWidth;
        await Task.Delay(300);
        window.UpdateLayout();
        bool Inside(FrameworkElement element) => element.TranslatePoint(new Point(element.ActualWidth, 0), window.CareNote).X <= window.CareNote.ActualWidth + .5;
        CheckReading(Inside(window.CareYes) && Inside(window.CareNo) && Inside(window.CareText), $"Вопрос помещается в самом узком окне, {window.ActualWidth}");
        Shot("sound-narrow");
        void Press() => window.CareNo.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Press();
        soundQuestion++;
        waitingSound.Remove(Lone);
        core.Say(new { type = "sound_waiting", sound_waiting = Waiting() });
        await Until(() => client.SoundWaiting?.Items.Count == 1);
        Click(window.CareNo);
        await Task.Delay(200);
        CheckReading(commands.All(line => !line.Contains("question-")) && window.CareNote.IsVisible, "Вопрос сменился под нажатой кнопкой: ответа нет, новый вопрос виден");
        Press();
        Click(window.CareYes);
        await Until(() => !window.CareNote.IsVisible);
        CheckReading(!window.CareNote.IsVisible && commands.Any(line => line.Contains("question-2") && line.Contains("true")), "Ответ дан на показанный вопрос, вопроса больше нет");
    }
}
