using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>Choosing and deleting several rows in the demo: --demo --recordings --bulk-delete-check --shots folder.</summary>
internal sealed partial class RecordingsDemo
{
    private (string Undo, List<Dictionary<string, object?>> Calls, List<(string Id, string Title, List<string> Calls)> Projects)? deletedItems;
    private readonly HashSet<string> stuck = [];

    private bool DeleteCommand(string command, JsonElement args, int request, Action<object> say)
    {
        if (command is not ("delete_items" or "restore_items")) return false;
        if (command == "restore_items")
        {
            if (deletedItems is not { } last || last.Undo != args.GetProperty("undo").GetString())
            {
                say(new { type = "reply", id = request, ok = false, error = new { code = "unknown_call", message = "Это удаление уже нельзя отменить." } });
                return true;
            }
            calls.AddRange(last.Calls);
            var back = last.Projects.Where(project => !projects.ContainsKey(project.Id)).Select(project => project.Id).ToArray();
            foreach (var project in last.Projects) projects[project.Id] = (project.Title, project.Calls);
            deletedItems = null;
            say(new { type = "reply", id = request, ok = true, changed = true, restored = last.Calls.Select(call => call["id"]), projects = back, failed = Array.Empty<object>() });
            return true;
        }
        string[] Ids(string name) => args.GetProperty(name).EnumerateArray().Select(item => item.GetString()!).ToArray();
        var chosen = Ids("projects");
        var keep = args.GetProperty("keep_calls").GetBoolean();
        var inside = chosen.SelectMany(id => projects[id].Calls).ToHashSet();
        var targets = Ids("calls").Where(id => !inside.Contains(id)).Concat(keep ? [] : inside).ToList();
        var skipped = new List<object>();
        foreach (var id in targets.ToArray())
        {
            var message = stuck.Contains(id) ? "Не удалось удалить запись (OSError). Возможно, её файлы открыты."
                : jobs.TryGetValue(id, out var job) && job["state"] is "running" or "waiting" ? "Сначала остановите обработку файла." : null;
            if (message == null) continue;
            targets.Remove(id);
            skipped.Add(new { id, code = "busy", message });
        }
        var touched = projects.Where(pair => chosen.Contains(pair.Key) || pair.Value.Calls.Intersect(targets).Any())
            .Select(pair => (pair.Key, pair.Value.Title, pair.Value.Calls.ToList())).ToList();
        var gone = new List<string>();
        var removed = targets.Select(Find).ToList();
        foreach (var id in chosen)
            if (!keep && projects[id].Calls.Except(targets).Any()) skipped.Add(new { id, code = "project_kept", message = "В проекте остались неудалённые записи." });
            else gone.Add(id);
        foreach (var id in gone) projects.Remove(id);
        foreach (var project in projects.Values) project.Calls.RemoveAll(targets.Contains);
        calls.RemoveAll(removed.Contains);
        deletedItems = (Guid.NewGuid().ToString("N"), removed, touched);
        say(new { type = "reply", id = request, ok = true, changed = removed.Count + gone.Count > 0, deleted = targets, projects = gone, skipped,
            undo = removed.Count + gone.Count > 0 ? deletedItems.Value.Undo : null });
        return true;
    }

    private async Task CheckBulkDelete()
    {
        Directory.CreateDirectory(shots!);
        var theme = Environment.GetEnvironmentVariable("HANDY_STENO_THEME") is { Length: > 0 } named ? named
            : ((App)Application.Current).Dark ? "dark" : "light";
        var page = window.CallsPage;
        const string Lecture = "project-demo-lecture", Notes = "project-demo-busy", Stand = "20000000-stend", Meeting = "20000000-planerka", Sound = "20000000-zvuk";
        // Another window may be in front while the demo runs: the focus inside ours is what counts.
        IInputElement? Focused() => FocusManager.GetFocusedElement(window);
        void Press(Key key) => (Focused() ?? window).RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
            Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        async Task Shot(string name) { await Task.Delay(200); Save($"bulk-{name}-{theme}.png"); }
        async Task Until(Func<bool> done) { for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50); }
        string[] Library() => client.Calls!.Select(call => call.Id).Order().ToArray();
        string[] Inside(string id) => client.Calls!.First(call => call.Id == id).Items!.Select(item => item.Id).ToArray();
        await Until(() => client.Calls != null);
        await Task.Delay(1000);
        window.Activate();

        // The keyboard: Space, Esc, Delete.
        page.FocusRow(Stand);
        Press(Key.Space);
        CheckReading(page.SelectionBar.IsVisible && page.SelectionText.Text == Speech.Text("calls.selected", BulkDelete.Count(1, 0)), "Пробел выбирает строку");
        CheckReading(!page.GatherButton.IsVisible, "Одну запись в проект не собрать");
        Press(Key.Space);
        CheckReading(!page.SelectionBar.IsVisible, "Второй пробел снимает выбор");
        page.SelectDemo(Stand);
        page.SelectDemo(Meeting, range: true);
        CheckReading(page.SelectionText.Text == Speech.Text("calls.selected", BulkDelete.Count(2, 0)) && page.GatherButton.IsVisible, "Диапазон из двух записей можно собрать в проект");
        page.ExpandProject(Lecture);
        page.SelectDemo(Lecture);
        page.SelectDemo("demo-part-2");
        CheckReading(page.SelectionText.Text == Speech.Text("calls.selected", BulkDelete.Count(2, 1)), "Запись выбранного проекта не считается дважды");
        CheckReading(!page.GatherButton.IsVisible, "Проект в другой проект не собрать");
        page.FocusRow(Stand);
        foreach (var width in new[] { 900, 420, 372 })
        {
            window.MinWidth = 300;
            window.Width = width;
            await Shot($"selected-{width}");
        }
        Press(Key.Delete);
        await Until(() => Focused() == page.QuestionCancel);
        CheckReading(page.SelectionQuestion.IsVisible && page.QuestionTitle.Text == Speech.Text("bulk.delete", BulkDelete.Count(5, 1)), "Delete спрашивает и считает записи проекта");
        CheckReading(page.QuestionText.Text.Contains(CallsText.Quoted("Курс по картам")), "Проект назван");
        CheckReading(Focused() == page.QuestionCancel, "Фокус стоит на «Отмена»");
        foreach (var width in new[] { 372, 420, 900 })
        {
            window.Width = width;
            await Shot($"question-{width}");
        }
        page.KeepRecords.IsChecked = true;
        CheckReading(page.QuestionTitle.Text == Speech.Text("bulk.delete-keep-project", BulkDelete.Count(2, 1)), "Записи проекта можно оставить");
        await Shot("question-keep-900");
        Press(Key.Escape);
        CheckReading(!page.SelectionQuestion.IsVisible && page.SelectionBar.IsVisible, "Esc закрывает вопрос, выбор остаётся");
        Press(Key.Escape);
        CheckReading(!page.SelectionBar.IsVisible, "Второй Esc снимает выбор");

        // Everything goes and comes back, with the animation and without it.
        var animations = RayMotion.Current.System;
        foreach (var moving in new[] { true, false })
        {
            RayMotion.Current.System = moving;
            var (before, parts) = (Library(), Inside(Lecture));
            foreach (var id in new[] { Stand, Meeting, Lecture }) page.SelectDemo(id);
            page.AskSelected();
            await page.DeleteSelected();
            CheckReading(!client.Calls!.Any(call => call.Id is Stand or Meeting or Lecture) && page.DeletedText.Text == Speech.Text("bulk.deleted", BulkDelete.Count(5, 1)),
                $"Удалено всё выбранное, анимация {(moving ? "включена" : "выключена")}");
            if (moving)
                foreach (var width in new[] { 372, 420, 900 })
                {
                    window.Width = width;
                    await Shot($"deleted-{width}");
                }
            await page.RestoreDeleted();
            CheckReading(Library().SequenceEqual(before) && Inside(Lecture).SequenceEqual(parts) && !page.DeletedNote.IsVisible,
                "«Отменить» вернуло записи, проект и порядок в нём");
        }
        RayMotion.Current.System = animations;

        page.SelectDemo(Lecture);
        page.AskSelected();
        page.KeepRecords.IsChecked = true;
        await page.DeleteSelected();
        CheckReading(client.Calls!.Any(call => call.Id == "demo-part-1") && page.DeletedText.Text == Speech.Text("bulk.deleted", BulkDelete.Count(0, 1)), "Проект исчез, записи остались");
        await page.RestoreDeleted();

        // Busy recordings are told before and after.
        page.Filter(ShelfFilter.Sound);
        page.SelectAll();
        CheckReading(Enumerable.Range(1, 99).Any(count => page.SelectionText.Text == Speech.Text("calls.selected", BulkDelete.Count(count, 0))), "Ctrl+A берёт только строки фильтра");
        page.Filter(ShelfFilter.Projects);
        page.AskSelected();
        CheckReading(page.QuestionText.Text.Contains(Fixed("bulk.selected-but-not-visible")), "Вопрос говорит о строках, которых не видно");
        page.CancelQuestion();
        Press(Key.Escape);
        page.Filter(ShelfFilter.All);
        stuck.Add(Meeting);
        foreach (var id in new[] { Notes, Meeting, Sound }) page.SelectDemo(id);
        page.AskSelected();
        CheckReading(page.QuestionText.Text.Contains(Speech.Text("bulk.will-stay") + "«Интервью с поставщиком»") && page.QuestionText.Text.Contains(CallsText.Quoted("Заметки к выставке")), "Занятая запись и её проект названы до удаления");
        await Shot("busy-900");
        await page.DeleteSelected();
        CheckReading(page.DeletedText.Text.Contains(Speech.Text("bulk.still-here")) && page.DeletedText.Text.Contains(CallsText.Quoted("Планёрка")) && page.DeletedText.Text.Contains(CallsText.Quoted("Заметки к выставке") + " — в проекте остались неудалённые записи") && client.Calls!.Any(call => call.Id == Meeting), "После частичной ошибки видно, что осталось");
        foreach (var width in new[] { 372, 420, 900 })
        {
            window.Width = width;
            await Shot($"partial-{width}");
        }
        await page.RestoreDeleted();
        CheckReading(Inside(Notes).Length == 2 && client.Calls!.Any(call => call.Id == Sound), "Отмена после частичной ошибки");
    }
}
