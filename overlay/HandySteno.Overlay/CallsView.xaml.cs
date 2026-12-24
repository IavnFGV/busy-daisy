using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// All recordings, by days: calls of this program and files. Each row has its sign of rays, its name, length and state.
/// Filters show calls, videos or sound. Opening never asks anything.
/// </summary>
public partial class CallsView : UserControl
{
    private static readonly (ShelfFilter Filter, string Name, RaySignForm? Form)[] Choices =
    [
        (ShelfFilter.All, Speech.Of("Все", "All"), null), (ShelfFilter.Calls, Speech.Of("Звонки", "Calls"), RaySignForm.Phone),
        (ShelfFilter.Video, Speech.Of("Видео", "Video"), RaySignForm.Camera), (ShelfFilter.Sound, Speech.Of("Звук", "Audio"), RaySignForm.Speaker),
        (ShelfFilter.Projects, Speech.Of("Проекты", "Projects"), RaySignForm.Project),
    ];
    private readonly Dictionary<string, RecordRow> rows = [];
    private readonly Dictionary<string, TextBlock> days = [];
    private readonly Dictionary<ShelfFilter, Button> filters = [];
    private readonly ArchiveRefresh refresh = new();
    private CallClient client = null!;
    private Listening listening = null!;
    private FileDesk files = null!;
    private Action<Func<Task>> run = null!;
    private (string Call, FrameworkElement Question)? asked;
    private ShelfFilter filter;
    private string? failed;
    private bool changingRow;
    private string? deletedCall;
    private readonly HashSet<string> expanded = [];
    private readonly ProjectSelection selection = new();
    private IReadOnlyList<string> fresh = [];
    private string? freshFolder;
    /// <param name="folder">Where they came from: the title of their project.</param>
    internal void Fresh(IReadOnlyList<string> ids, string? folder) => (fresh, freshFolder) = (ids, folder);

    /// <summary>A folder may bring files opened before, and some of them already belong to a project.</summary>
    private string[] Loose()
    {
        var owned = (client.Calls ?? []).SelectMany(call => call.Items ?? []).Select(item => item.Id).ToHashSet();
        return fresh.Where(id => !owned.Contains(id)).ToArray();
    }

    private void GatherFresh(object sender, RoutedEventArgs e) => Gather(Loose(), freshFolder);
    private void GatherSelected(object sender, RoutedEventArgs e) => Gather(selection.Ids);
    private void Gather(IEnumerable<string> ids, string? title = null)
    {
        var calls = ids.ToArray();
        if (calls.Length < 2) return;
        run(async () =>
        {
            var id = await client.CreateProjectAsync(calls, title);
            selection.Clear();
            ShowAdded(null);
            expanded.Add(id);
            await client.ListCallsAsync();
            Draw();
        });
    }

    public CallsView()
    {
        InitializeComponent();
        WatchKeys();
        FileBar.SuppressRepeats(this);
        foreach (var (choice, name, form) in Choices)
        {
            var words = new StackPanel { Orientation = Orientation.Horizontal };
            if (form is { } kind)
                // Like every sign of rays: under the mouse it gathers into the daisy, its tail runs around (RayHover).
                words.Children.Add(new MenuIconView { Icon = KindIcon(kind), Width = 20, Height = 20, Margin = new Thickness(0, 0, 6, 0) });
            words.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = words, Margin = new Thickness(0, 0, 2, 0), Padding = new Thickness(10, 0, 10, 0) };
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => Choose(choice);
            filters[choice] = button;
            Filters.Children.Add(button);
        }
        filters[ShelfFilter.Working] = WorkingButton;
        WorkingButton.PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            WorkingMenu(false);
        };
        WorkingButton.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Apps && !((e.Key == Key.F10 || e.SystemKey == Key.F10) && Keyboard.Modifiers == ModifierKeys.Shift)) return;
            e.Handled = true;
            WorkingMenu(true);
        };
        DrawFilters();
    }

    private void ChooseWorking(object sender, RoutedEventArgs e) => Choose(ShelfFilter.Working);

    /// <summary>Records and records inside projects, each with its file work.</summary>
    private IEnumerable<(SavedCall Call, FileWork? Work)> AllWork() => (client.Calls ?? [])
        .SelectMany(call => call.Sort == Kinds.Project ? call.Items ?? [] : new[] { call })
        .Select(call => (call, files.Of(call.Id, call.File) ?? files.Job(call.Id)));

    private void WorkingMenu(bool keyboard)
    {
        var all = AllWork().ToList();
        var menu = ContextMenus.Create(WorkingButton, keyboard);
        void Add(string name, FileAction action, Func<FileWork?, bool> which)
        {
            var ids = all.Where(item => which(item.Work)).Select(item => item.Call.Id).ToList();
            var item = new MenuItem { Header = name, IsEnabled = ids.Count > 0 };
            item.Click += (_, _) => { foreach (var id in ids) FileBar.Do(action, id, client, files, run, this); };
            menu.Items.Add(item);
        }
        Add(Speech.Of("Остановить все", "Stop all"), FileAction.Stop, work => work is { Active: true });
        Add(Speech.Of("Продолжить все", "Resume all"), FileAction.Continue, work => work is { State: "paused" });
        menu.IsOpen = true;
    }

    /// <summary>The filter of work shows itself only while there is some, with the sign of the file being recognised.</summary>
    private void DrawWorking()
    {
        var working = AllWork().Where(item => Shelf.InWork(item.Work)).ToList();
        var queue = client.VisibleMinutesQueue;
        var count = working.Count + queue.Count(item => item.Active);
        DrawMinutesQueue();
        if (working.Count == 0 && queue.Count == 0 && filter == ShelfFilter.Working) filter = ShelfFilter.All;
        WorkingButton.Visibility = working.Count > 0 || queue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WorkingText.Text = Speech.Of($"В работе · {count}", $"In progress · {count}");
        AutomationProperties.SetName(WorkingButton, Speech.Of($"В работе: {count}", $"In progress: {count}"));
        if (working.Count == 0)
        {
            var current = queue.FirstOrDefault(item => item.State == "running") ?? queue.FirstOrDefault(item => item.Active) ?? queue.FirstOrDefault();
            if (current != null && AllWork().FirstOrDefault(item => item.Call.Id == current.Call).Call is { } queued)
                WorkingSign.State = Shelf.Sign(queued, null);
            return;
        }
        var (call, work) = working.FirstOrDefault(item => item.Work is { State: "running" }) is { Call: not null } running ? running : working[0];
        WorkingSign.State = Shelf.Sign(call, work);
    }

    /// <summary>The chosen recording is shown now.</summary>
    internal event Action? Opened;

    /// <summary>A recording is about to be opened from this row. The sign of the row is where its ring starts.</summary>
    internal event Action<string, FrameworkElement, RaySignState>? Opening;

    /// <summary>The user has chosen files, the window takes them.</summary>
    internal event Action<IReadOnlyList<string>>? Picked;

    internal void Use(CallClient value, Action<Func<Task>> command, Listening sound, FileDesk desk) =>
        (client, run, listening, files) = (value, command, sound, desk);

    internal void Begin() => asked = null;
    internal Func<string, bool>? IsSeparate { get; set; }
    internal Func<string, FrameworkElement, Task>? OpenSeparate { get; set; }
    internal Action<string>? CloseSeparate { get; set; }
    /// <summary>The recording is open here, now choose who makes its minutes.</summary>
    internal Action<string>? MinutesAsked { get; set; }
    /// <summary>Opens a record from its row with the usual unrolling, or plainly when the row is not on screen.</summary>
    internal void OpenFromRow(string id)
    {
        if (rows.TryGetValue(id, out var row) && row.IsVisible) Open(id, row.Sign, row.SignState);
        else Open(id);
    }

    internal FrameworkElement? RowSign(string id) => rows.TryGetValue(id, out var row) && row.IsVisible ? row.Sign : null;
    internal FrameworkElement? ReturnSign(string id)
    {
        if (RowSign(id) == null)
        {
            var owner = client.Calls?.FirstOrDefault(call => call.Items?.Any(item => item.Id == id) == true);
            if (owner != null) expanded.Add(owner.Id);
            Choose(ShelfFilter.All);
        }
        if (!rows.TryGetValue(id, out var row) || !row.IsVisible) return null;
        row.BringIntoView();
        UpdateLayout();
        return row.Sign;
    }
    internal Task OpenSeparateDemo(string id) => OpenSeparate!(id, rows[id].Sign);
    internal void RedrawSeparate() { foreach (var row in rows.Values) row.Invalidate(); Draw(); }


    /// <summary>Several files have been added: what has become of them, until it is put away.</summary>
    internal void ShowAdded(string? text)
    {
        AddedText.Text = text ?? "";
        Added.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private string? vdReport;
    private bool vdWorking;

    /// <summary>The offer to move records of Video Descriptor, then what has become of them, until it is put away.</summary>
    private void DrawVd()
    {
        var offered = VdText.Offered(client) && !client.Busy;
        VdOffer.Visibility = offered || vdWorking || vdReport != null ? Visibility.Visible : Visibility.Collapsed;
        VdOfferText.Text = vdWorking ? VdText.Working : vdReport ?? VdText.Offer;
        var asking = vdReport == null && !vdWorking;
        VdMove.Visibility = VdLater.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        VdDone.Visibility = vdReport != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ImportVd(object sender, RoutedEventArgs e) => run(async () =>
    {
        vdWorking = true;
        DrawVd();
        try { vdReport = VdText.Report(await client.ImportVdAsync()); }
        catch (CoreException error) { vdReport = error.Message; }
        finally
        {
            vdWorking = false;
            refresh.Invalidate();
            if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
            Draw();
            VdDone.Focus();
        }
    });

    private void DeclineVd(object sender, RoutedEventArgs e) => run(() => client.DeclineVdAsync());

    private void CloseVd(object sender, RoutedEventArgs e)
    {
        vdReport = null;
        Draw();
        FocusFileButton();
    }

    private void HideAdded(object sender, RoutedEventArgs e)
    {
        ShowAdded(null);
        FocusFileButton();
    }

    internal void Refresh(bool visible, bool starting)
    {
        // Any file that changes its state may change the list: a new one, an end, an error.
        if (changingRow) return;
        var jobs = string.Join(";", client.FileJobs.Select(job => $"{job.Call}:{job.State}:{job.Stage}"));
        if (!refresh.Take(visible, starting || client.Busy || client.CoreLost, client.Recordings?.Folder, jobs, client.FileJob?.State)) return;
        refresh.Pending = true;
        run(async () =>
        {
            try
            {
                await client.ListCallsAsync();
                failed = null;
            }
            catch (CoreException error) { failed = error.Message; }
            finally
            {
                refresh.Pending = false;
                if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
            }
        });
    }

    private void Choose(ShelfFilter value)
    {
        if (changingRow) return;
        var changed = filter != value;
        filter = value;
        DrawFilters();
        Draw();
    }

    private static string KindIcon(RaySignForm form) => form switch
    {
        RaySignForm.Phone => "phone",
        RaySignForm.Camera => "camera",
        RaySignForm.Speaker => "sound",
        _ => "project",
    };

    private void DrawFilters()
    {
        foreach (var (choice, button) in filters)
        {
            var on = choice == filter;
            if (on) button.SetResourceReference(BackgroundProperty, "Tint");
            else button.ClearValue(BackgroundProperty);
            button.SetResourceReference(ForegroundProperty, on ? "Ink" : "Muted");
            button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, on ? Speech.Of("выбрано", "selected") : "");
        }
    }

    internal void Draw()
    {
        if (changingRow) return;
        selection.Retain((client.Calls ?? []).SelectMany(call => new[] { call.Id }.Concat(call.Items?.Select(item => item.Id) ?? [])));
        if (filter == ShelfFilter.Projects && client.Calls?.Any(call => call.Sort == Kinds.Project) != true) filter = ShelfFilter.All;
        DrawWorking();
        DrawFilters();
        filters[ShelfFilter.Projects].Visibility = client.Calls?.Any(call => call.Sort == Kinds.Project) == true ? Visibility.Visible : Visibility.Collapsed;
        GatherAdded.IsEnabled = Loose().Length >= 2 && !client.Busy;
        GatherAdded.ToolTip = freshFolder == null ? null : Speech.Of($"Проект будет называться «{freshFolder}»", $"The project will be named “{freshFolder}”");
        var viewport = Scroll.Template?.FindName("PART_ScrollContentPresenter", Scroll) as FrameworkElement;
        var first = IsVisible && viewport != null
            ? ArchiveAnchor.Capture(Rows.Children.OfType<FrameworkElement>().Where(row => row.Tag is string)
                .Select(row => ((string)row.Tag, row.TranslatePoint(new Point(), viewport).Y, row.ActualHeight)), viewport.ActualHeight)
            : null;

        DrawVd();
        Note.Text = client.Busy ? Speech.Of("Идёт запись звонка. Прежние записи можно открыть в новом окне без звука, файлы и протоколы подождут в очереди.", "A call is being recorded. You can open earlier recordings in a new window without sound; files and minutes will wait in the queue.") : "";
        Note.Visibility = Note.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        var now = DateTime.Now;
        var calls = client.Calls ?? [];
        // The work goes in the order of the queue, without days.
        IReadOnlyList<ShelfDay> shelf = filter == ShelfFilter.Working
            ? [Shelf.Queue(calls, call => files.Of(call.Id, call.File) ?? files.Job(call.Id), client.FileJobs)]
            : Shelf.Group(calls, filter, now);
        DrawEmpty(calls.Count, shelf.Count);
        if (filter == ShelfFilter.Working && client.VisibleMinutesQueue.Count > 0) Empty.Visibility = Visibility.Collapsed;

        foreach (var gone in rows.Keys.Except(calls.SelectMany(call => new[] { call.Id }.Concat(call.Items?.Select(item => item.Id) ?? []))).ToList()) rows.Remove(gone);
        var wanted = new List<UIElement>();
        foreach (var day in shelf)
        {
            if (!days.TryGetValue(day.Name, out var heading))
            {
                days[day.Name] = heading = new TextBlock { Text = day.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 14, 8, 4) }.Sized("NoteSize");
                heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            }
            if (day.Name != "") wanted.Add(heading);
            foreach (var call in day.Calls)
            {
                if (!rows.TryGetValue(call.Id, out var row)) rows[call.Id] = row = new RecordRow(this, call.Id);
                row.Draw(call, files.Of(call.Id, call.File) ?? files.Job(call.Id), now);
                wanted.Add(asked?.Call == call.Id ? asked.Value.Question : row);
                if (call.Sort == Kinds.Project && expanded.Contains(call.Id))
                    foreach (var item in call.Items ?? [])
                    {
                        if (!rows.TryGetValue(item.Id, out var child)) rows[item.Id] = child = new RecordRow(this, item.Id);
                        child.Draw(item with { Project = call.Id }, files.Of(item.Id, item.File), now);
                        child.Margin = new Thickness(36, 0, 0, 2);
                        wanted.Add(child);
                    }
            }
        }
        for (var i = Rows.Children.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Rows.Children[i])) Rows.Children.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
            if (i >= Rows.Children.Count || Rows.Children[i] != wanted[i])
            {
                Rows.Children.Remove(wanted[i]);
                Rows.Children.Insert(i, wanted[i]);
            }
        DrawSelection();
        if (first is { } before &&
            wanted.OfType<FrameworkElement>().FirstOrDefault(row => Equals(row.Tag, before.Call)) is { } anchor)
        {
            Scroll.UpdateLayout();
            var offset = before.RestoreOffset(Scroll.VerticalOffset, anchor.TranslatePoint(new Point(), viewport!).Y);
            if (Math.Abs(offset - Scroll.VerticalOffset) > 0.1) Scroll.ScrollToVerticalOffset(offset);
        }
    }

    /// <summary>Loading, a failure, nothing at all, nothing of this kind: each is said in words, with what to do.</summary>
    private void DrawEmpty(int all, int shown)
    {
        var (title, text, button) = (client.Calls, failed) switch
        {
            (_, { } why) => (Speech.Of("Не удалось прочитать папку записей", "Could not read the recordings folder"), why, Speech.Of("Повторить", "Try again")),
            (null, _) when client.Recordings == null => (Speech.Of("Записей здесь нет", "No recordings here"), Speech.Of("Эта обработка не хранит записи на компьютере.", "This processing keeps no recordings on the computer."), ""),
            (null, _) => (Speech.Of("Читаем папку записей…", "Reading the recordings folder…"), "", ""),
            _ when all == 0 => (Speech.Of("Здесь появятся записи", "Your recordings will appear here"), Speech.Of("Звонки попадают сюда сами. Готовый файл можно открыть кнопкой или перетащить в окно.", "Calls get here by themselves. Open an existing file with the button or drag it into the window."), ""),
            _ when shown == 0 => (Speech.Of("Ничего не нашлось", "Nothing found"), Speech.Of("Записей такого вида нет.", "There are no recordings of this kind."), Speech.Of("Показать все", "Show all")),
            _ => ("", "", ""),
        };
        Empty.Visibility = title == "" ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Text = title;
        EmptyText.Text = text;
        EmptyText.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        EmptyButton.Content = button;
        EmptyButton.Visibility = button == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    private void EmptyAction(object sender, RoutedEventArgs e)
    {
        if (failed != null)
        {
            failed = null;
            refresh.Invalidate();
            if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
            Draw();
        }
        else Choose(ShelfFilter.All);
    }

    internal void Open(string call, FrameworkElement? sign = null, RaySignState? state = null, Action? then = null) => run(async () =>
    {
        if (changingRow) return;
        if (IsSeparate?.Invoke(call) == true && OpenSeparate != null)
        {
            await OpenSeparate(call, sign ?? RowSign(call) ?? this);
            return;
        }
        if (client.Busy)
        {
            if (OpenSeparate != null && sign != null) await OpenSeparate(call, sign);
            return;
        }
        listening.Stop();
        if (sign != null && state != null && client.Calls?.Any(item => item.Id == call && item.Sort == Kinds.Project) != true)
            Opening?.Invoke(call, sign, state);
        if (client.Calls?.Any(item => item.Id == call && item.Sort == Kinds.Project) == true) await client.OpenProjectAsync(call);
        else await client.OpenCallAsync(call);
        Opened?.Invoke();
        then?.Invoke();
    });

    private void OpenFile(object sender, RoutedEventArgs e)
    {
        if (FilePicker.PickMany(Window.GetWindow(this)!) is { Count: > 0 } paths) Picked?.Invoke(paths);
    }

    /// <summary>The first recording in the list, for the keyboard after the window opens.</summary>
    internal void FocusFirst()
    {
        if (Rows.Children.OfType<RecordRow>().FirstOrDefault() is { } row) row.FocusOpen();
        else FocusFileButton();
    }

    private void FocusFileButton()
    {
        if (OpenButton.IsVisible) OpenButton.Focus();
        else if (Window.GetWindow(this) is MinutesWindow window) window.FocusFileButton();
    }

    /// <summary>For the demo: the same as pressing a filter.</summary>
    internal void Filter(ShelfFilter value) => Choose(value);
    internal void ExpandProject(string id) { expanded.Add(id); Draw(); }

    /// <summary>For the demo: the same as pressing a row.</summary>
    internal void OpenRow(string call)
    {
        if (rows.TryGetValue(call, out var row)) row.Press();
    }

    internal void LightRowDemo(string call, bool on) => rows[call].DemoLit = on;
    internal string FirstWaitingDemo() => AllWork().First(item => item.Work is { State: "waiting" } && rows.ContainsKey(item.Call.Id)).Call.Id;
    internal ContextMenu? OpenRowMenuDemo(string call) => rows[call].OpenMenu(false, new Point(180, 30));

    internal void FocusRow(string call)
    {
        if (rows.TryGetValue(call, out var row)) row.FocusOpen();
    }

    private FrameworkElement Question(SavedCall call)
    {
        var words = new StackPanel();
        words.Children.Add(new TextBlock
        {
            Text = Speech.Of($"{(call.Imported ? "Удалить расшифровку?" : "Удалить звонок целиком?")} {Shelf.Title(call)}", $"{(call.Imported ? "Delete the transcript?" : "Delete the whole call?")} {Shelf.Title(call)}"),
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        words.Children.Add(new TextBlock
        {
            Text = CallsText.Deleting(call), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8),
        });
        var delete = new Button { Content = Speech.Of("Удалить", "Delete"), Style = (Style)FindResource("Primary"), Padding = new Thickness(14, 0, 14, 0) };
        delete.Click += (_, _) => run(() => Delete(call));
        var keep = new Button { Content = Speech.Of("Оставить", "Keep"), Margin = new Thickness(6, 0, 0, 0) };
        keep.Click += (_, _) => Back(call.Id);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(delete);
        actions.Children.Add(keep);
        words.Children.Add(actions);
        Dispatcher.BeginInvoke(() => keep.Focus(), DispatcherPriority.Input);
        var frame = new Border { Tag = call.Id, Child = words, CornerRadius = new CornerRadius(9), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 4) };
        frame.SetResourceReference(Border.BackgroundProperty, "WarningTint");
        frame.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Back(call.Id);
        };
        return frame;
    }

    private async Task Delete(SavedCall call)
    {
        if (changingRow) return;
        asked = null;
        Draw();
        rows.TryGetValue(call.Id, out var row);
        changingRow = true;
        OpenButton.Focus();
        RestoreButton.IsEnabled = false;
        Rows.IsHitTestVisible = false;
        try
        {
            if (client.Id == call.Id) listening.Release();
            else listening.Stop();
            await client.DeleteCallAsync(call.Id);
            files.Forget(call.Id);
            (deletedCall, batch) = (call.Id, null);
            if (row != null && row.IsVisible) await row.Transition(false);
            await client.ListCallsAsync();
        }
        finally
        {
            row?.ResetTransition();
            Rows.IsHitTestVisible = true;
            changingRow = false;
            RestoreButton.IsEnabled = true;
            DrawNote();
            refresh.Invalidate();
            Draw();
            if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
        }
    }

    private void Restore(object sender, RoutedEventArgs e) => run(RestoreDeleted);

    /// <summary>Deletes the row of a record opened elsewhere, with the same fading and «Отменить».</summary>
    internal Task DeleteById(string id)
    {
        var call = client.Calls?.FirstOrDefault(item => item.Id == id);
        var work = call == null ? null : client.FileJobs.LastOrDefault(job => job.Call == id);
        if (call == null || !RecordDelete.Allowed(call, client.Busy ? client.Id : null, work?.Active == true, IsSeparate?.Invoke(id) == true))
            return Task.CompletedTask;
        return Delete(call);
    }

    internal Task DeleteDemoRow(string call) => Delete(client.Calls!.First(item => item.Id == call));

    internal async Task RestoreDeleted()
    {
        if (batch != null)
        {
            await RestoreBatch();
            return;
        }
        if (changingRow || deletedCall is not { } call) return;
        changingRow = true;
        RestoreButton.IsEnabled = false;
        RecordRow? row = null;
        try
        {
            await client.RestoreCallAsync(call);
            deletedCall = null;
            await client.ListCallsAsync();
            changingRow = false;
            DrawNote();
            Draw();
            if (!rows.TryGetValue(call, out row) || !Rows.Children.Contains(row))
            {
                filter = ShelfFilter.All;
                Draw();
            }
            changingRow = true;
            if (rows.TryGetValue(call, out row) && row.IsVisible)
            {
                Rows.IsHitTestVisible = false;
                await row.Transition(true);
            }
        }
        finally
        {
            row?.ResetTransition();
            Rows.IsHitTestVisible = true;
            changingRow = false;
            RestoreButton.IsEnabled = true;
            DrawNote();
            refresh.Invalidate();
            Draw();
            if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
        }
    }

    /// <summary>A new name in place of the row. Enter keeps it, Esc leaves the old one.</summary>
    private FrameworkElement Renaming(SavedCall call)
    {
        var title = Shelf.Title(call);
        var box = new TextBox { Text = title, MaxLength = 500, Height = 38, Margin = new Thickness(0, 0, 0, 6) }.Sized("TextSize");
        AutomationProperties.SetName(box, Speech.Of("Название записи", "Recording name"));
        void Save()
        {
            var name = box.Text.Trim();
            if (name == "" || name == title)
            {
                Back(call.Id);
                return;
            }
            run(async () =>
            {
                try { if (call.Sort == Kinds.Project) await client.RenameProjectAsync(call.Id, name); else await client.RenameCallAsync(call.Id, name); }
                finally { Back(call.Id); }
            });
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Save();
            else if (e.Key == Key.Escape) Back(call.Id);
            else return;
            e.Handled = true;
        };
        var save = new Button { Content = Speech.Of("Сохранить", "Save"), Style = (Style)FindResource("Primary"), Padding = new Thickness(14, 0, 14, 0) };
        save.Click += (_, _) => Save();
        var cancel = new Button { Content = Speech.Of("Отмена", "Cancel"), Margin = new Thickness(6, 0, 0, 0) };
        cancel.Click += (_, _) => Back(call.Id);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        var words = new StackPanel();
        words.Children.Add(box);
        words.Children.Add(actions);
        Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
        var frame = new Border { Tag = call.Id, Child = words, CornerRadius = new CornerRadius(9), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 4) };
        frame.SetResourceReference(Border.BackgroundProperty, "Tint");
        return frame;
    }

    private void Back(string call)
    {
        asked = null;
        Draw();
        FocusRow(call);
    }

    private void Ask(SavedCall call, FrameworkElement target, bool keyboard = false)
    {
        if (changingRow || IsSeparate?.Invoke(call.Id) == true) return;
        if (call.Sort == Kinds.Project)
        {
            var menu = ContextMenus.Create(target, keyboard || !target.IsMouseOver);
            var apart = new MenuItem { Header = Speech.Of("Разобрать проект — записи останутся", "Take the project apart, keep the recordings") };
            apart.Click += (_, _) => run(() => client.DissolveProjectAsync(call.Id));
            var remove = new MenuItem { Header = Speech.Of("Удалить вместе с записями…", "Delete with the recordings…"),
                IsEnabled = call.Items?.Any(item => IsSeparate?.Invoke(item.Id) == true) != true };
            remove.Click += (_, _) => DeleteProject(call);
            menu.Items.Add(apart); menu.Items.Add(remove); menu.IsOpen = true;
            return;
        }
        if (call.Project is { } project)
        {
            run(() => client.RemoveFromProjectAsync(project, call.Id));
            return;
        }
        asked = (call.Id, Question(call));
        Draw();
    }

    private void Rename(SavedCall call)
    {
        if (changingRow) return;
        asked = (call.Id, Renaming(call));
        Draw();
    }

    /// <summary>Frames are read only from the disk of this computer and never from the cloud: that would start a download.</summary>
    private static readonly Dictionary<string, ImageSource?> Pictures = [];

    private static ImageSource? Picture(string? path)
    {
        if (path == null) return null;
        if (Pictures.TryGetValue(path, out var known)) return known;
        ImageSource? picture = null;
        try
        {
            const FileAttributes cloud = FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000;
            if (File.Exists(path) && (File.GetAttributes(path) & cloud) == 0)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(path);
                image.DecodePixelWidth = 224;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.EndInit();
                image.Freeze();
                picture = image;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                          or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        return Pictures[path] = picture;
    }

    private sealed class RecordRow : Grid
    {
        private readonly CallsView list;
        private readonly Button open, delete, action, find, rename, expand, close, more;
        private readonly TextBlock title, meta, state, has;
        private readonly Border picture, mark;
        private readonly RaySign ring, kind;
        private readonly Ellipse disc;
        private readonly StackPanel buttons;
        private readonly FrameworkElement[] textParts;
        private SavedCall call = null!;
        private FileWork? file;
        private (SavedCall, FileWork?, bool Busy, string? Shown, string? Folder, string Day, bool Chosen)? drawn;

        internal RaySignState SignState => ring.State;

        /// <summary>The one menu of a row: by the right button, by «⋯» and by the keyboard (menu key, Shift+F10).</summary>
        internal ContextMenu? OpenMenu(bool keyboard, Point? position = null, FrameworkElement? from = null)
        {
            var menu = from != null ? ContextMenus.ForButton(from) : ContextMenus.Create(open, keyboard, position);
            var id = call.Id;
            var separate = list.IsSeparate?.Invoke(id) == true;
            void Add(string name, Action action, bool enabled = true, string keys = "")
            {
                var item = new MenuItem { Header = name, IsEnabled = enabled, InputGestureText = keys };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
            void Line()
            {
                if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
            }
            if (call.Sort == Kinds.Project)
            {
                Add(Speech.Of("Переименовать", "Rename"), () => list.Rename(call), rename.IsEnabled, "F2");
                Add(Speech.Of("Составить протоколы", "Write minutes"), () => list.AskQueue(call.Items ?? [], () => list.FocusRow(id)), !list.client.MinutesQueue.Any(item => item.Active));
                Line();
                Add(Speech.Of("Разобрать проект — записи останутся", "Take the project apart, keep the recordings"), () => list.run(() => list.client.DissolveProjectAsync(id)));
                Add(Speech.Of("Удалить вместе с записями…", "Delete with the recordings…"), () => list.DeleteProject(call), call.Items?.Any(item => list.IsSeparate?.Invoke(item.Id) == true) != true);
            }
            else if (separate)
            {
                if (list.OpenSeparate != null) Add(Speech.Of("Показать окно записи", "Show the recording window"), () => list.run(() => list.OpenSeparate(id, sign)));
                Add(Speech.Of("Закрыть окно", "Close the window"), () => list.CloseSeparate?.Invoke(id));
                Line();
                Add(Speech.Of("Переименовать", "Rename"), () => list.Rename(call), rename.IsEnabled, "F2");
            }
            else
            {
                Add(Speech.Of("Открыть", "Open"), () => list.Open(id, sign, ring.State), !list.client.Busy && !call.Missing);
                if (list.OpenSeparate != null)
                    Add(Speech.Of("Открыть в новом окне", "Open in a new window"), () => list.run(() => list.OpenSeparate(id, sign)), !call.Missing, "Ctrl+Enter");
                Line();
                Add(Speech.Of("Переименовать", "Rename"), () => list.Rename(call), rename.IsEnabled, "F2");
                Add(Speech.Of("Разобрать, кто говорит", "Work out who speaks"), () => list.run(() => list.client.FindSpeakersAsync(id)), !call.Missing && !list.client.Busy);
                if (list.MinutesAsked != null && RecordMinutes.Offered(call))
                    Add(RecordMinutes.Name, () => list.Open(id, sign, ring.State, () => list.MinutesAsked(id)), RecordMinutes.Allowed(call, file, list.client.Busy));
                if (file != null && FileText.Action(file) is var next && next != FileAction.None)
                    Add(StepName(next, file), () => FileBar.Do(next, id, list.client, list.files, list.run, list));
                if (file != null && FileText.Action(file) != FileAction.Find && FileText.CanFind(file))
                    Add(Speech.Of("Указать файл", "Locate the file"), () => FileBar.Do(FileAction.Find, id, list.client, list.files, list.run, list));
                Line();
                Add(call.Project == null ? Speech.Of("Удалить", "Delete") : Speech.Of("Убрать из проекта", "Remove from the project"), () => list.Ask(call, open, keyboard), delete.IsEnabled, "Delete");
            }
            var last = menu.Items.OfType<Separator>().LastOrDefault();
            var choose = new MenuItem { Header = list.selection.Ids.Contains(id) ? Speech.Of("Снять выбор", "Clear selection") : Speech.Of("Выбрать", "Select"), InputGestureText = Speech.Of("Пробел", "Space") };
            choose.Click += (_, _) => list.Select(call);
            menu.Items.Insert(last == null ? menu.Items.Count : menu.Items.IndexOf(last), choose);
            menu.IsOpen = true;
            return menu;
        }

        public RecordRow(CallsView list, string id)
        {
            this.list = list;
            Tag = id;
            Margin = new Thickness(0, 0, 0, 2);

            picture = new Border { Width = 104, Height = 58, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left };
            disc = new Ellipse { Width = 38, Height = 38, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -6) };
            disc.SetResourceReference(Shape.FillProperty, "Surface");
            ring = new RaySign { Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            kind = new RaySign { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var sign = new Grid();
            sign.Children.Add(ring);
            sign.Children.Add(kind);
            var cover = new Grid { Width = 112, Height = 60 };
            cover.Children.Add(picture);
            cover.Children.Add(disc);
            cover.Children.Add(sign);
            this.sign = sign;

            title = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }.Sized("TextSize");
            meta = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) }.Sized("NoteSize");
            meta.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0) };
            words.Children.Add(title);
            words.Children.Add(meta);
            has = new TextBlock { TextAlignment = TextAlignment.Right }.Sized("NoteSize");
            has.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            state = new TextBlock { TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap, MaxWidth = 220 }.Sized("NoteSize");
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(has);
            right.Children.Add(state);
            var inside = new Grid();
            inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inside.ColumnDefinitions.Add(new ColumnDefinition());
            inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SetColumn(words, 1);
            SetColumn(right, 2);
            inside.Children.Add(cover);
            inside.Children.Add(words);
            inside.Children.Add(right);
            // Room on the right for the buttons of the row, as in the mock-up; more buttons lie over the state.
            open = new Button { Content = inside, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 8, 110, 8), MinHeight = 76 };
            open.Click += (_, _) =>
            {
                if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) list.Select(call);
                else list.Open(id, this.sign, ring.State);
            };
            PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle || call.Sort == Kinds.Project || call.Missing || list.OpenSeparate == null) return;
                e.Handled = true;
                list.run(() => list.OpenSeparate(id, sign));
            };
            PreviewMouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                OpenMenu(false);
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Apps && !((e.Key == Key.F10 || e.SystemKey == Key.F10) && Keyboard.Modifiers == ModifierKeys.Shift)) return;
                e.Handled = true;
                OpenMenu(true);
            };
            open.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && call.Sort != Kinds.Project && list.OpenSeparate != null)
                    list.run(() => list.OpenSeparate(id, sign));
                else if (e.Key == Key.Space && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift or ModifierKeys.Control)
                {
                    if (!e.IsRepeat) list.Select(call);
                }
                else if (e.Key == Key.F2 && rename!.IsEnabled) list.Rename(call);
                else if (e.Key == Key.Delete && delete!.IsEnabled) list.Ask(call, open, keyboard: true);
                else return;
                e.Handled = true;
            };

            expand = Quiet("▸", () => { if (!list.expanded.Add(id)) list.expanded.Remove(id); list.Draw(); });
            rename = Quiet(Speech.Of("Переименовать", "Rename"), () => list.Rename(call), "rename");
            rename.ToolTip = Speech.Of("Переименовать, F2", "Rename, F2");
            action = Quiet("", () =>
            {
                if (file != null) FileBar.Do(FileText.Action(file), id, list.client, list.files, list.run, list);
            });
            // The next step for a file is a sign of rays too; its words go to the tooltip.
            action.Style = (Style)list.FindResource("Bare");
            action.Content = new MenuIconView { Width = 30, Height = 30 };
            find = Quiet(Speech.Of("Указать файл", "Locate the file"), () =>
            {
                if (file != null && FileText.CanFind(file)) FileBar.Do(FileAction.Find, id, list.client, list.files, list.run, list);
            });
            delete = Quiet(Speech.Of("Удалить", "Delete"), () => list.Ask(call, delete!), "delete");
            close = Quiet(Speech.Of("Закрыть окно", "Close the window"), () => list.CloseSeparate?.Invoke(id), "close");
            buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 8, 0), Opacity = 0 };
            // Just the dots, no button around them: under the mouse they gather into the daisy like every sign of rays.
            more = Quiet(Speech.Of("Ещё", "More"), () => OpenMenu(false, from: more!), "more");
            more.ToolTip = Speech.Of("Ещё: открыть, переименовать, удалить", "More: open, rename, delete");
            more.Style = (Style)list.FindResource("Bare");
            ((MenuIconView)more.Content).Width = ((MenuIconView)more.Content).Height = 32;
            // Under the mouse «⋯» and the next step for a file, if there is one. Everything else is in the menu.
            buttons.Children.Add(action);
            buttons.Children.Add(more);
            var shelf = new Border { Child = buttons, HorizontalAlignment = HorizontalAlignment.Right, CornerRadius = new CornerRadius(9), IsHitTestVisible = false };
            this.shelf = shelf;
            Children.Add(open);
            mark = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 10, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            mark.SetResourceReference(Border.BackgroundProperty, "Accent");
            Children.Add(mark);
            Children.Add(shelf);
            expand.HorizontalAlignment = HorizontalAlignment.Left;
            expand.VerticalAlignment = VerticalAlignment.Center;
            expand.Width = 26;
            expand.Padding = new Thickness(0);
            Children.Add(expand);
            // Reading order in a row: the project arrow on the left, the row itself, then its buttons on the right.
            expand.TabIndex = 0;
            open.TabIndex = 1;
            KeyboardNavigation.SetTabIndex(shelf, 2);
            textParts = [words, right, picture, disc, shelf, expand];
            // Buttons of a row show up under the mouse and the keyboard, as in the mock-up.
            MouseEnter += (_, _) => Lit();
            MouseLeave += (_, _) => Lit();
            IsKeyboardFocusWithinChanged += (_, _) => Lit();
        }

        private readonly Grid sign;
        public FrameworkElement Sign => sign;
        public void Invalidate() => drawn = null;
        private readonly Border shelf;

        // Transitions 28 and 71: the chevron turns a quarter, 0.15 s, as in recording-window.html.
        private void TurnChevron(bool open)
        {
            if (expand.Content is not TextBlock chevron)
            {
                chevron = new TextBlock { Text = "▸", RenderTransformOrigin = new Point(.5, .5), RenderTransform = new RotateTransform() };
                expand.Content = chevron;
            }
            var turn = (RotateTransform)chevron.RenderTransform;
            var angle = open ? 90 : 0;
            if (turn.Angle == angle && !turn.HasAnimatedProperties) return;
            if (!RayMotion.Current.Allows(RayRole.Morph) || !IsLoaded)
            {
                turn.BeginAnimation(RotateTransform.AngleProperty, null);
                turn.Angle = angle;
                return;
            }
            var spin = new DoubleAnimation(angle, TimeSpan.FromSeconds(Timings.Get("chevron").Seconds)) { FillBehavior = FillBehavior.Stop };
            spin.Completed += (_, _) => turn.Angle = angle;
            turn.BeginAnimation(RotateTransform.AngleProperty, spin);
        }

        /// <summary>With an icon the words go to the tooltip and to the screen reader.</summary>
        /// <summary>Stopping a file that only waits takes it out of the queue.</summary>
        private static string StepName(FileAction next, FileWork? work) =>
            next == FileAction.Stop && work is { State: "waiting" } ? Speech.Of("Убрать из очереди", "Remove from the queue") : FileText.Name(next);

        private Button Quiet(string text, Action click, string? icon = null)
        {
            var button = new Button { Content = text, Style = (Style)list.FindResource("Quiet") };
            if (icon is { } shape)
            {
                button.Content = new MenuIconView { Icon = shape, Width = 22, Height = 22 };
                button.ToolTip = text;
                button.Padding = new Thickness(7, 0, 7, 0);
                AutomationProperties.SetName(button, text);
            }
            button.Click += (_, _) => click();
            return button;
        }

        private bool demoLit;

        /// <summary>The demo shows a row as under the mouse.</summary>
        internal bool DemoLit
        {
            set { demoLit = value; Lit(); }
        }

        private void Lit()
        {
            var lit = IsMouseOver || IsKeyboardFocusWithin || demoLit;
            buttons.Opacity = lit ? 1 : 0;
            shelf.IsHitTestVisible = lit;
            if (lit)
                SetResourceReference(BackgroundProperty, "Tint");
            else
                ClearValue(BackgroundProperty);
        }

        public void Draw(SavedCall now, FileWork? work, DateTime today)
        {
            Margin = new Thickness(now.Project != null && list.filter == ShelfFilter.All ? 36 : 0, 0, 0, 2);
            var client = list.client;
            var folder = client.Recordings?.Folder;
            var day = Shelf.Day(now.Started, today);
            var chosen = list.IsChosen(now);
            var key = (now, work, client.Busy, client.Id, folder, day, chosen);
            Show(expand, now.Sort == Kinds.Project);
            TurnChevron(list.expanded.Contains(now.Id));
            AutomationProperties.SetName(expand, Speech.Of("Раскрыть или свернуть записи проекта", "Show or hide the recordings of the project"));
            Show(mark, chosen);
            if (drawn == key) return;
            (drawn, call, file) = (key, now, work);
            var name = Shelf.Title(call);
            title.Text = name;
            meta.Text = Shelf.Meta(call, work, today);
            if (call.Project is { } owner) meta.Text += Speech.Of($". В проекте «{Shelf.Title(list.client.Calls!.First(c => c.Id == owner))}»", $". In the project “{Shelf.Title(list.client.Calls!.First(c => c.Id == owner))}”");
            delete.ToolTip = call.Project == null ? Speech.Of("Удалить, Delete", "Delete, Delete") : Speech.Of("Убрать из проекта, Delete", "Remove from the project, Delete");
            has.Text = Shelf.Has(call);
            has.Visibility = has.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            state.Text = Shelf.State(call, work, client.Busy, Shelf.QueuePlace(client.FileJobs, call.Id));
            state.Visibility = state.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            state.SetResourceReference(TextBlock.ForegroundProperty, work is { State: "failed" } ? "Warning" : "Muted");
            open.ToolTip = work is { State: "failed", Error: { } error } ? error.Message : null;

            var image = Picture(Shelf.Cover(folder, call));
            picture.Background = image == null ? null : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            picture.Visibility = disc.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
            // With a picture the sign sits at its corner, without one it stands alone.
            var size = image == null ? 60 : 44;
            (ring.Width, ring.Height) = (size, size);
            (kind.Width, kind.Height) = (size * .36, size * .36);
            sign.Width = sign.Height = size;
            sign.HorizontalAlignment = image == null ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            sign.VerticalAlignment = image == null ? VerticalAlignment.Center : VerticalAlignment.Bottom;
            sign.Margin = image == null ? default : new Thickness(0, 0, -5, -9);
            ring.State = Shelf.Sign(call, work);
            ring.Number = call.Sort == Kinds.Project ? call.Items?.Count ?? 0 : null;
            kind.Visibility = call.Sort == Kinds.Project ? Visibility.Collapsed : Visibility.Visible;
            kind.State = new RaySignState { Form = Shelf.Form(call), Count = 12, Quiet = true };

            var separate = list.IsSeparate?.Invoke(call.Id) == true;
            open.IsEnabled = (!client.Busy || separate || call.Sort != Kinds.Project) && !call.Missing;
            Show(close, separate);
            Lit();
            Show(delete, !separate);
            if (separate)
            {
                meta.Text += Speech.Of(" · Открыта в окне", " · Open in a window");
                has.Visibility = Visibility.Collapsed;
                // The progress of a file in work stays, its own window or not.
                if (!Shelf.InWork(work)) state.Visibility = Visibility.Collapsed;
            }
            open.ToolTip ??= client.Busy ? Speech.Of("Открыть в новом окне без звука", "Open in a new window without sound") : null;
            ToolTipService.SetShowOnDisabled(open, true);
            if (separate || call.Id == client.Id || chosen) open.SetResourceReference(BackgroundProperty, "Tint");
            else open.ClearValue(BackgroundProperty);
            AutomationProperties.SetItemStatus(open, chosen ? Speech.Of("выбрана", "selected") : "");
            AutomationProperties.SetName(open, string.Join(". ", new[] { chosen ? Speech.Of("Выбрана", "Selected") : "", name, meta.Text, has.Text, state.Text, open.ToolTip as string ?? "" }
                .Where(text => text != "")) + (separate ? Speech.Of(". Открыта в отдельном окне", ". Open in its own window") : call.Id == client.Id ? Speech.Of(". Открыта сейчас", ". Open now") : ""));
            AutomationProperties.SetHelpText(open, Speech.Of("Пробел — выбрать, Ctrl+Enter — открыть в новом окне, F2 — переименовать, Delete — удалить, Shift+F10 — меню", "Space selects, Ctrl+Enter opens in a new window, F2 renames, Delete deletes, Shift+F10 opens the menu"));
            AutomationProperties.SetName(delete, Speech.Of($"{(call.Project == null ? "Удалить" : "Убрать из проекта")}: {name}", $"{(call.Project == null ? "Delete" : "Remove from the project")}: {name}"));
            AutomationProperties.SetName(rename, Speech.Of($"Переименовать: {name}", $"Rename: {name}"));
            var focused = Keyboard.FocusedElement as Button;
            delete.IsEnabled = !separate && work is not { Active: true };
            var next = work == null ? FileAction.None : FileText.Action(work);
            var step = StepName(next, work);
            ((MenuIconView)action.Content).Icon = next switch
            {
                FileAction.Stop => work is { State: "waiting" } ? "close" : "stop",
                FileAction.Continue => "start",
                _ => "open-file",
            };
            action.ToolTip = step;
            AutomationProperties.SetName(action, $"{step}: {name}");
            AutomationProperties.SetName(find, Speech.Of($"Указать файл: {name}", $"Locate the file: {name}"));
            Show(action, next != FileAction.None);
            Show(find, work != null && next != FileAction.Find && FileText.CanFind(work));
            if (focused != null && (focused == action || focused == find || focused == delete) &&
                (!focused.IsVisible || !focused.IsEnabled)) FocusOpen();
        }

        public async Task Transition(bool returning)
        {
            if (!RayMotion.Current.Allows(RayRole.Morph)) return;
            UpdateLayout();
            var height = ActualHeight;
            if (height <= 0) return;
            var margin = Margin;
            ClipToBounds = true;
            void Size(double progress)
            {
                Height = height * progress;
                Margin = new Thickness(margin.Left, margin.Top * progress, margin.Right, margin.Bottom * progress);
            }
            void Silence(double amount)
            {
                ring.Silence = kind.Silence = amount;
                var text = Math.Clamp((amount * 560 - 120) / 300, 0, 1);
                text *= text;
                foreach (var part in textParts)
                {
                    part.Opacity = 1 - text;
                    part.RenderTransform = new TranslateTransform(-8 * text, 0);
                }
            }
            if (returning)
            {
                Silence(1);
                Size(0);
                await Animate(240, p => Size(Ease(p)));
                await Animate(560, p => Silence(1 - p));
            }
            else
            {
                await Animate(560, Silence);
                await Animate(240, p => Size(1 - Ease(p)));
            }
        }

        private static double Ease(double p) => p * p * (3 - 2 * p);

        private async Task Animate(int milliseconds, Action<double> frame)
        {
            var clock = Stopwatch.StartNew();
            while (IsVisible && RayMotion.Current.Allows(RayRole.Morph) && clock.ElapsedMilliseconds < milliseconds)
            {
                frame((double)clock.ElapsedMilliseconds / milliseconds);
                await Task.Delay(16);
            }
            frame(1);
        }

        public void ResetTransition()
        {
            ClearValue(HeightProperty);
            ClipToBounds = false;
            Margin = new Thickness(Margin.Left, 0, 0, 2);
            ring.Silence = kind.Silence = 0;
            foreach (var part in textParts)
            {
                part.ClearValue(OpacityProperty);
                part.ClearValue(RenderTransformProperty);
            }
        }

        public void Press() => list.Open((string)Tag, sign, ring.State);

        public void FocusOpen()
        {
            if (open.IsEnabled) open.Focus();
        }

        private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
