using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>--recordings --care-check --shots folder: damaged files and the question about lone sound (#303).</summary>
internal sealed partial class RecordingsDemo
{
    private const string Torn = "20000000-stend", Lone = "20000000-staroe";
    private static readonly bool careCheck = Environment.GetCommandLineArgs().Contains("--care-check");
    private bool settingsDamaged = careCheck, projectsDamaged = careCheck;
    private readonly List<string> waitingSound = careCheck ? [Lone, Torn] : [];

    private object[] Waiting() => [.. waitingSound.Select(id => new { id, title = (string?)null, why = new { state = id == Torn ? "partial" : "unread", lost_after_s = new[] { 31.0 }, text_until_s = 62.0, sound_s = 94.0, phrases = 0 } })];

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
                var answered = args.GetProperty("calls").EnumerateArray().Select(call => call.GetString()).ToHashSet();
                waitingSound.RemoveAll(call => answered.Contains(call));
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
        Click(window.CareYes);
        await Until(() => !window.CareNote.IsVisible);
        CheckReading(!window.CareNote.IsVisible && commands.Any(line => line.Contains(Torn) && line.Contains("true")), "Ответ дан про показанные записи, вопроса больше нет");
    }
}
