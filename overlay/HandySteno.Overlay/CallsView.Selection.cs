using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Choosing several rows and deleting them at once. The words and the counting are in BulkDelete.</summary>
public partial class CallsView
{
    private Window? keysOf;
    private bool asking, askedFromRow;
    private string? selectionTold, noteTold, questionTold;
    /// <summary>The last deletion of several rows, its names and what it can still give back.</summary>
    private (string? Undo, Dictionary<string, string> Names, string Text)? batch;

    private IEnumerable<string> VisibleIds() => Rows.Children.OfType<RecordRow>().Select(row => (string)row.Tag);

    private bool IsChosen(SavedCall call) => selection.Ids.Contains(call.Id) || call.Project is { } owner && selection.Ids.Contains(owner);

    private string? Reason(SavedCall call) => BulkDelete.Reason(call, client.Busy ? client.Id : null,
        (files.Of(call.Id, call.File) ?? files.Job(call.Id)) is { Active: true }, IsSeparate?.Invoke(call.Id) == true);

    private void Select(SavedCall call)
    {
        if (changingRow) return;
        QueueQuestion.Visibility = Visibility.Collapsed;
        selection.Choose(call.Id, VisibleIds().ToArray(), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        Draw();
    }

    /// <summary>Everything the filter shows and that can be deleted now.</summary>
    internal void SelectAll()
    {
        var known = (client.Calls ?? []).Concat((client.Calls ?? []).SelectMany(call => call.Items ?? [])).DistinctBy(call => call.Id).ToDictionary(call => call.Id);
        selection.Set(VisibleIds().Where(id => known.TryGetValue(id, out var call) && !call.Missing
            && (call.Sort == Kinds.Project ? (call.Items ?? []).All(item => Reason(item) == null) : Reason(call) == null)));
        Draw();
    }

    private void WatchKeys()
    {
        Loaded += (_, _) =>
        {
            if (keysOf != null) keysOf.PreviewKeyDown -= SelectionKeys;
            keysOf = Window.GetWindow(this);
            if (keysOf != null) keysOf.PreviewKeyDown += SelectionKeys;
        };
        Unloaded += (_, _) =>
        {
            if (keysOf != null) keysOf.PreviewKeyDown -= SelectionKeys;
            keysOf = null;
        };
    }

    /// <summary>Ctrl+A, Delete and Esc work wherever the focus is in the window with the list.</summary>
    private void SelectionKeys(object sender, KeyEventArgs e)
    {
        if (!IsVisible || changingRow || asked != null) return;
        if (e.Key == Key.Escape && QueueQuestion.Visibility == Visibility.Visible)
        {
            if (QueueModel.IsDropDownOpen) QueueModel.IsDropDownOpen = false;
            CloseQueueQuestion();
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBoxBase or MenuItem or ComboBox) return;
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) SelectAll();
        else if (e.Key == Key.Escape && asking) CancelQuestion();
        else if (e.Key == Key.Escape && selection.Ids.Count > 0) DropSelection();
        else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && selection.Ids.Count > 0) AskSelected();
        else return;
        e.Handled = true;
    }

    private void ClearSelected(object sender, RoutedEventArgs e) => DropSelection();

    private void DropSelection()
    {
        var lost = SelectionBar.IsKeyboardFocusWithin || SelectionQuestion.IsKeyboardFocusWithin;
        selection.Clear();
        QueueQuestion.Visibility = Visibility.Collapsed;
        asking = false;
        Draw();
        if (lost) FocusFirst();
    }

    private void AskSelected(object sender, RoutedEventArgs e) => AskSelected();

    internal void AskSelected()
    {
        if (changingRow || asking || selection.Ids.Count == 0) return;
        QueueQuestion.Visibility = Visibility.Collapsed;
        (asking, askedFromRow) = (true, false);
        WithRecords.IsChecked = true;
        Draw();
        Dispatcher.BeginInvoke(() => QuestionCancel.Focus(), DispatcherPriority.Input);
    }

    /// <summary>From the menu of one project: the same question for it alone.</summary>
    private void DeleteProject(SavedCall call)
    {
        if (changingRow) return;
        asking = false;
        selection.Set([call.Id]);
        AskSelected();
        askedFromRow = true;
    }

    private void CancelQuestion(object sender, RoutedEventArgs e) => CancelQuestion();

    internal void CancelQuestion()
    {
        var back = selection.Ids.FirstOrDefault(id => rows.TryGetValue(id, out var row) && row.IsVisible);
        asking = false;
        if (askedFromRow) selection.Clear();
        Draw();
        if (back != null) FocusRow(back);
        else FocusFirst();
    }

    private void KeepChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && asking) DrawSelection();
    }

    private void DrawSelection()
    {
        var calls = client.Calls ?? [];
        var (records, projects) = BulkDelete.Chosen(calls, selection.Ids);
        if (records.Count + projects.Count == 0) asking = false;
        SelectionBar.Visibility = records.Count + projects.Count > 0 && !asking ? Visibility.Visible : Visibility.Collapsed;
        SelectionQuestion.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        SelectionText.Text = records.Count + projects.Count == 0 ? "" : Speech.Of($"Выбрано: {BulkDelete.Count(records.Count, projects.Count)}", $"Selected: {BulkDelete.Count(records.Count, projects.Count)}");
        Announce.Changed(SelectionText, SelectionText.Text, ref selectionTold);
        QueueMinutesButton.Visibility = records.Count > 1 || projects.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        QueueMinutesButton.IsEnabled = !client.MinutesQueue.Any(item => item.Active);
        GatherButton.Visibility = BulkDelete.CanGather(calls, selection.Ids) && !client.Busy ? Visibility.Visible : Visibility.Collapsed;
        if (!asking)
        {
            questionTold = null;
            return;
        }
        KeepChoice.Visibility = projects.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var plan = Plan();
        var visible = VisibleIds().ToHashSet();
        QuestionTitle.Text = BulkDelete.Question(plan);
        QuestionText.Text = BulkDelete.Details(plan, records.Concat(projects).Count(call => !visible.Contains(call.Id)));
        QuestionDelete.Visibility = plan.Nothing ? Visibility.Collapsed : Visibility.Visible;
        Announce.Changed(QuestionTitle, QuestionTitle.Text + QuestionText.Text, ref questionTold);
    }

    private SavedCall[] queueCalls = [];
    private MinutesModel[] queueModels = [];
    private MinutesModel? SelectedQueueModel => QueueModel.SelectedIndex is var index && index >= 0 && index < queueModels.Length ? queueModels[index] : null;
    private Action? queueReturnFocus;
    private string? queueTold;
    private IReadOnlyList<MinutesQueueItem>? drawnQueue;
    private IReadOnlyList<SavedCall>? drawnQueueCalls;

    private void AskQueueMinutes(object sender, RoutedEventArgs e)
    {
        var (records, projects) = BulkDelete.Chosen(client.Calls ?? [], selection.Ids);
        AskQueue(records.Concat(projects.SelectMany(project => project.Items ?? [])), () => QueueMinutesButton.Focus());
    }

    private void AskQueue(IEnumerable<SavedCall> calls, Action returnFocus)
    {
        queueReturnFocus = returnFocus;
        var chosen = calls.DistinctBy(call => call.Id).ToArray();
        queueCalls = chosen.Where(call => !call.Missing && !call.Away && (call.File == null || call.File.State == "done")).ToArray();
        QueueQuestion.Visibility = Visibility.Visible;
        var unsplit = queueCalls.Count(call => !call.Minutes && (call.Parts is not { Count: > 0 } || call.Parts.Any(part => part.Speaker == null)));
        QueueQuestionText.Text = queueCalls.Length == 0 ? Speech.Of("Нет готовых записей для протокола.", "No finished recordings to write minutes for.")
            : Speech.Of($"Составить протоколы для {BulkDelete.Records(queueCalls.Length, genitive: true)}? Готовые протоколы будут пропущены.", $"Write minutes for {BulkDelete.Records(queueCalls.Length, genitive: true)}? Finished minutes will be skipped.");
        if (chosen.Length > queueCalls.Length) QueueQuestionText.Text += Speech.Of($" Недоступных или ещё не готовых записей: {chosen.Length - queueCalls.Length}.", $" Recordings unavailable or not ready yet: {chosen.Length - queueCalls.Length}.");
        if (unsplit > 0) QueueQuestionText.Text += Speech.Of($" У {BulkDelete.Records(unsplit, genitive: true)} собеседники ещё не полностью разобраны. Можно продолжить.", $" Speakers are not fully told apart yet in {BulkDelete.Records(unsplit, genitive: true)}. You can go on.");
        queueModels = client.MinutesModels.Where(model => model.Ready).ToArray();
        QueueModel.ItemsSource = queueModels.Select(model => model.Name).ToArray();
        QueueModel.SelectedIndex = 0;
        DrawQueueConsent();
        Dispatcher.BeginInvoke(() => { if (QueueQuestion.IsVisible) QueueCancel.Focus(); }, DispatcherPriority.Input);
    }

    private void QueueModelChanged(object sender, SelectionChangedEventArgs e) => DrawQueueConsent();

    private void DrawQueueConsent()
    {
        if (QueueConfirm == null) return;
        var model = SelectedQueueModel;
        QueueConfirm.IsEnabled = model != null && queueCalls.Length > 0;
        QueueConfirm.Content = model is { Cloud: true } ? Speech.Of("Разрешить и составить", "Allow and write") : Speech.Of("Составить протоколы", "Write minutes");
        QueueConsentText.Text = model == null ? Speech.Of("Настройте подключение к модели.", "Set up a connection to a model.") : model.Cloud
            ? Speech.Of($"Разрешить отправку текста {BulkDelete.Records(queueCalls.Length, genitive: true)} в {model.Name} ({model.Model}), {model.Address}? {MinutesText.Warning(model)}", $"Allow sending the text of {BulkDelete.Records(queueCalls.Length, genitive: true)} to {model.Name} ({model.Model}), {model.Address}? {MinutesText.Warning(model)}")
            : Speech.Of($"Модель {model.Model}: текст этих записей остаётся на компьютере.", $"Model {model.Model}: the text of these recordings stays on the computer.");
    }

    private void CancelQueueMinutes(object sender, RoutedEventArgs e) => CloseQueueQuestion();

    private void CloseQueueQuestion()
    {
        QueueQuestion.Visibility = Visibility.Collapsed;
        queueReturnFocus?.Invoke();
        queueReturnFocus = null;
    }

    private void ConfirmQueueMinutes(object sender, RoutedEventArgs e)
    {
        if (queueCalls.Length == 0 || SelectedQueueModel is not { } model) return;
        var ids = queueCalls.Select(call => call.Id).ToArray();
        QueueQuestion.Visibility = Visibility.Collapsed;
        run(async () =>
        {
            if (await client.StartMinutesQueueAsync(ids, MinutesRequest.For(model)))
            {
                selection.Clear();
                Choose(ShelfFilter.Working);
            }
        });
    }

    private void StopQueueMinutes(object sender, RoutedEventArgs e)
    {
        if (client.MinutesQueue.Any(item => item.Active))
            run(() => client.StopMinutesQueueAsync());
        else
        {
            client.HideMinutesQueue();
            Draw();
            FocusFirst();
        }
    }

    private void DrawMinutesQueue()
    {
        var queue = client.VisibleMinutesQueue;
        QueueProgress.Visibility = filter == ShelfFilter.Working && queue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (QueueProgress.Visibility != Visibility.Visible)
        {
            drawnQueue = null;
            queueTold = null;
            return;
        }
        if (ReferenceEquals(drawnQueue, queue) && ReferenceEquals(drawnQueueCalls, client.Calls)) return;
        (drawnQueue, drawnQueueCalls) = (queue, client.Calls);
        var names = AllWork().ToDictionary(item => item.Call.Id, item => Shelf.Title(item.Call));
        var active = queue.Count(item => item.Active);
        QueueSummary.Text = active > 0 ? Speech.Of($"Протоколы · осталось: {BulkDelete.Records(active)}", $"Minutes · left: {BulkDelete.Records(active)}") : Speech.Of("Очередь завершена", "The queue is finished");
        if (queue.FirstOrDefault(item => item.State == "running") is { } current)
            QueueSummary.Text += Speech.Of($" · сейчас: {names.GetValueOrDefault(current.Call, current.Call)}", $" · now: {names.GetValueOrDefault(current.Call, current.Call)}");
        QueueStop.Content = active > 0 ? Speech.Of("Остановить очередь", "Stop the queue") : Speech.Of("Скрыть", "Hide");
        QueueRows.Children.Clear();
        foreach (var item in queue)
        {
            var row = new DockPanel();
            if (item.Active)
            {
                var stop = new Button { Content = Speech.Of("Убрать", "Remove") };
                AutomationProperties.SetName(stop, Speech.Of($"Убрать из очереди: {names.GetValueOrDefault(item.Call, item.Call)}", $"Remove from the queue: {names.GetValueOrDefault(item.Call, item.Call)}"));
                stop.Click += (_, _) => run(() => client.StopMinutesQueueAsync(item.Call));
                DockPanel.SetDock(stop, Dock.Right);
                row.Children.Add(stop);
            }
            var state = item.State switch { "waiting" => Speech.Of("Ждёт", "Waiting"), "running" => Speech.Of("Составляется", "Being written"), "done" => Speech.Of("Готово", "Done"), "failed" => Speech.Of("Сбой", "Failed"), "skipped" => Speech.Of("Пропущено", "Skipped"), _ => Speech.Of("Остановлено", "Stopped") };
            var description = state;
            if (item.Reason is { Length: > 0 } reason)
                description = reason.StartsWith(state) ? reason : $"{state} — {reason}";
            row.Children.Add(new TextBlock { Text = $"{names.GetValueOrDefault(item.Call, item.Call)} · {description}", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            QueueRows.Children.Add(row);
        }
        var status = string.Join(". ", QueueRows.Children.OfType<DockPanel>()
            .Select(row => row.Children.OfType<TextBlock>().Single().Text));
        Announce.Changed(QueueSummary, QueueSummary.Text + ". " + status, ref queueTold);
    }

    private BulkPlan Plan() => BulkDelete.Plan(client.Calls ?? [], selection.Ids, projectsKeep, Reason);

    private bool projectsKeep => KeepChoice.Visibility == Visibility.Visible && KeepRecords.IsChecked == true;

    private void DeleteSelected(object sender, RoutedEventArgs e) => run(DeleteSelected);

    internal async Task DeleteSelected()
    {
        if (changingRow || !asking || Plan().Nothing) return;
        var calls = client.Calls ?? [];
        var (records, projects) = BulkDelete.Chosen(calls, selection.Ids);
        var keep = projectsKeep;
        var names = calls.Concat(calls.SelectMany(call => call.Items ?? [])).DistinctBy(call => call.Id).ToDictionary(call => call.Id, Shelf.Title);
        StartChange();
        var fading = new List<RecordRow>();
        try
        {
            listening.Stop();
            var answer = await client.DeleteItemsAsync(records.Select(call => call.Id), projects.Select(call => call.Id), keep);
            foreach (var id in answer.Deleted) files.Forget(id);
            asking = false;
            selection.Clear();
            batch = (answer.Undo, names, BulkDelete.Result(answer, id => names.GetValueOrDefault(id, Speech.Of("Запись", "Recording"))));
            deletedCall = null;
            DrawSelection();
            fading = Moving(answer.Deleted.Concat(answer.Projects));
            await Task.WhenAll(fading.Select(row => row.Transition(false)));
            await client.ListCallsAsync();
        }
        finally { EndChange(fading); }
        FocusFirst();
    }

    private async Task RestoreBatch()
    {
        if (changingRow || batch is not { Undo: { } undo } last) return;
        StartChange();
        var fading = new List<RecordRow>();
        try
        {
            var answer = await client.RestoreItemsAsync(undo);
            batch = answer.Failed.Count == 0 ? null
                : (undo, last.Names, BulkDelete.Returned(answer, id => last.Names.GetValueOrDefault(id, Speech.Of("Запись", "Recording"))));
            await client.ListCallsAsync();
            changingRow = false;
            Draw();
            if (!Moving(answer.Restored.Concat(answer.Projects)).Any())
            {
                filter = ShelfFilter.All;
                Draw();
            }
            changingRow = true;
            fading = Moving(answer.Restored.Concat(answer.Projects));
            await Task.WhenAll(fading.Select(row => row.Transition(true)));
        }
        finally { EndChange(fading); }
        FocusFirst();
    }

    /// <summary>Only rows on the screen fade: the rest change unseen.</summary>
    private List<RecordRow> Moving(IEnumerable<string> ids) => ids.Distinct()
        .Select(id => rows.GetValueOrDefault(id)).OfType<RecordRow>()
        .Where(row => row.IsVisible && Rows.Children.Contains(row)
            && row.TranslatePoint(new Point(), Scroll) is var at && at.Y < Scroll.ActualHeight && at.Y + row.ActualHeight > 0).ToList();

    private void StartChange()
    {
        changingRow = true;
        OpenButton.Focus();
        RestoreButton.IsEnabled = QuestionDelete.IsEnabled = QuestionCancel.IsEnabled = Rows.IsHitTestVisible = false;
    }

    private void EndChange(IEnumerable<RecordRow> moved)
    {
        foreach (var row in moved) row.ResetTransition();
        RestoreButton.IsEnabled = QuestionDelete.IsEnabled = QuestionCancel.IsEnabled = Rows.IsHitTestVisible = true;
        changingRow = false;
        refresh.Invalidate();
        DrawNote();
        Draw();
        if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
    }

    private void DrawNote()
    {
        DeletedText.Text = batch?.Text ?? (deletedCall != null ? Speech.Of("Запись удалена", "The recording was deleted") : "");
        DeletedNote.Visibility = DeletedText.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        RestoreButton.Visibility = batch == null || batch.Value.Undo != null ? Visibility.Visible : Visibility.Collapsed;
        Announce.Changed(DeletedText, DeletedText.Text, ref noteTold);
    }

    private void HideNote(object sender, RoutedEventArgs e)
    {
        (batch, deletedCall) = (null, null);
        DrawNote();
        FocusFirst();
    }

    /// <summary>For the demo: the same as Ctrl or Shift with a click.</summary>
    internal void SelectDemo(string id, bool range = false)
    {
        selection.Choose(id, VisibleIds().ToArray(), range);
        Draw();
    }
}
