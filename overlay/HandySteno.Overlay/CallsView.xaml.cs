using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Calls in the folder: open one or throw it away. A file being transcribed shows its progress in its own line.</summary>
public partial class CallsView : UserControl
{
    private readonly Dictionary<string, CallRow> rows = [];
    private readonly ArchiveRefresh refresh = new();
    private CallClient client = null!;
    private Listening listening = null!;
    private FileDesk files = null!;
    private Action<Func<Task>> run = null!;
    private (string Call, Border Question)? asked;

    public CallsView()
    {
        InitializeComponent();
        FileBar.SuppressRepeats(this);
    }

    /// <summary>The chosen call is shown now.</summary>
    internal event Action? Opened;

    internal void Use(CallClient value, Action<Func<Task>> command, Listening sound, FileDesk desk) =>
        (client, run, listening, files) = (value, command, sound, desk);

    internal void Begin() => asked = null;

    internal void Refresh(bool visible, bool starting)
    {
        var job = client.FileJob;
        if (!refresh.Take(visible, starting || client.Busy || client.CoreLost, client.Recordings?.Folder, job?.Call, job?.State)) return;
        refresh.Pending = true;
        run(async () =>
        {
            try { await client.ListCallsAsync(); }
            finally
            {
                refresh.Pending = false;
                if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
            }
        });
    }

    internal void Draw()
    {
        var viewport = Scroll.Template?.FindName("PART_ScrollContentPresenter", Scroll) as FrameworkElement;
        var first = IsVisible && viewport != null
            ? ArchiveAnchor.Capture(Rows.Children.OfType<FrameworkElement>()
                .Select(row => ((string)row.Tag, row.TranslatePoint(new Point(), viewport).Y, row.ActualHeight)), viewport.ActualHeight)
            : null;

        Note.Text = client.Calls switch
        {
            _ when client.Busy => "Идёт запись. Открыть прошлый звонок можно будет после неё.",
            null => "Читаем папку…",
            { Count: 0 } => "В папке записей пока пусто.",
            _ => "",
        };
        Note.Visibility = Note.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        var calls = client.Calls ?? [];
        foreach (var gone in rows.Keys.Except(calls.Select(call => call.Id)).ToList()) rows.Remove(gone);
        var wanted = new List<UIElement>();
        foreach (var call in calls)
        {
            if (!rows.TryGetValue(call.Id, out var row)) rows[call.Id] = row = new CallRow(this, call.Id);
            row.Draw(call, files.Of(call.Id, call.File));
            wanted.Add(asked?.Call == call.Id ? asked.Value.Question : row);
        }
        for (var i = Rows.Children.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Rows.Children[i])) Rows.Children.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
            if (i >= Rows.Children.Count || Rows.Children[i] != wanted[i])
            {
                Rows.Children.Remove(wanted[i]);
                Rows.Children.Insert(i, wanted[i]);
            }
        if (first is { } before &&
            wanted.OfType<FrameworkElement>().FirstOrDefault(row => Equals(row.Tag, before.Call)) is { } anchor)
        {
            Scroll.UpdateLayout();
            var offset = before.RestoreOffset(Scroll.VerticalOffset, anchor.TranslatePoint(new Point(), viewport!).Y);
            if (Math.Abs(offset - Scroll.VerticalOffset) > 0.1) Scroll.ScrollToVerticalOffset(offset);
        }
    }

    internal void Open(string call) => run(async () =>
    {
        listening.Stop();
        await client.OpenCallAsync(call);
        Opened?.Invoke();
    });

    private void OpenFile(object sender, RoutedEventArgs e)
    {
        if (FilePicker.Pick(Window.GetWindow(this)!, "Готовая запись") is { } path) run(() => files.ImportAsync(path));
    }

    private Border Question(SavedCall call)
    {
        var words = new StackPanel();
        words.Children.Add(new TextBlock
        {
            Text = $"{(call.Imported ? "Удалить расшифровку?" : "Удалить звонок целиком?")} {CallsText.Name(call, DateTime.Now)}",
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        words.Children.Add(new TextBlock
        {
            Text = CallsText.Deleting(call), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8),
        });
        var delete = new Button { Content = "Удалить", Style = (Style)FindResource("Primary"), Padding = new Thickness(14, 0, 14, 0) };
        delete.Click += (_, _) => run(async () =>
        {
            asked = null;
            listening.Stop(); // Open files cannot be thrown away.
            try
            {
                await client.DeleteCallAsync(call.Id);
                files.Forget(call.Id);
            }
            finally
            {
                refresh.Invalidate();
                if (Window.GetWindow(this) is MinutesWindow window) window.RefreshArchive();
            }
        });
        var keep = new Button { Content = "Оставить", Margin = new Thickness(6, 0, 0, 0) };
        keep.Click += (_, _) =>
        {
            asked = null;
            Draw();
            if (rows.TryGetValue(call.Id, out var row)) row.FocusOpen();
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(delete);
        actions.Children.Add(keep);
        words.Children.Add(actions);
        Dispatcher.BeginInvoke(() => keep.Focus(), DispatcherPriority.Input);
        var frame = new Border { Tag = call.Id, Child = words, CornerRadius = new CornerRadius(9), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 4) };
        frame.SetResourceReference(Border.BackgroundProperty, "WarningTint");
        return frame;
    }

    private void Ask(SavedCall call)
    {
        asked = (call.Id, Question(call));
        Draw();
    }

    private sealed class CallRow : DockPanel
    {
        private readonly CallsView list;
        private readonly Button open, delete, action, find;
        private readonly TextBlock title, about, facts, progress;
        private readonly Grid track;
        private readonly ColumnDefinition done = new(), rest = new();
        private SavedCall call = null!;
        private FileWork? file;
        private (SavedCall, FileWork?, bool Busy, string? Shown)? drawn;

        public CallRow(CallsView list, string id)
        {
            this.list = list;
            Tag = id;
            Margin = new Thickness(0, 0, 0, 4);
            delete = new Button { Content = "Удалить", Style = (Style)list.FindResource("Quiet") };
            delete.Click += (_, _) => list.Ask(call);
            action = new Button { Style = (Style)list.FindResource("Quiet") };
            action.Click += (_, _) =>
            {
                if (file != null) FileBar.Do(FileText.Action(file), id, list.client, list.files, list.run, list);
            };
            find = new Button { Content = "Указать файл", Style = (Style)list.FindResource("Quiet") };
            find.Click += (_, _) =>
            {
                if (file != null && FileText.CanFind(file)) FileBar.Do(FileAction.Find, id, list.client, list.files, list.run, list);
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4, 4, 0, 0) };
            buttons.Children.Add(action);
            buttons.Children.Add(find);
            buttons.Children.Add(delete);
            SetDock(buttons, Dock.Right);

            title = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            about = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            progress = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            facts = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            facts.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var filled = new Border { CornerRadius = new CornerRadius(4) };
            filled.SetResourceReference(Border.BackgroundProperty, "Accent");
            var whole = new Border { CornerRadius = new CornerRadius(4) };
            whole.SetResourceReference(Border.BackgroundProperty, "Line");
            Grid.SetColumnSpan(whole, 2);
            track = new Grid { Height = 8, Margin = new Thickness(0, 6, 0, 2) };
            track.ColumnDefinitions.Add(done);
            track.ColumnDefinitions.Add(rest);
            track.Children.Add(whole);
            track.Children.Add(filled);
            var words = new StackPanel();
            foreach (var part in new UIElement[] { title, about, progress, track, facts }) words.Children.Add(part);
            open = new Button { Content = words, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 8, 10, 8) };
            open.Click += (_, _) =>
            {
                if (file == null || FileText.Closed(file) is not { } why) list.Open(id);
                else list.run(() => throw new CoreException(why));
            };
            Children.Add(buttons);
            Children.Add(open);
        }

        public void Draw(SavedCall now, FileWork? work)
        {
            var client = list.client;
            var state = (now, work, client.Busy, client.Id);
            if (drawn == state) return;
            (drawn, call, file) = (state, now, work);
            var name = CallsText.Name(call, DateTime.Now);
            title.Text = name;
            about.Text = call.Topic ?? call.Words ?? "";
            Show(about, about.Text != "");
            facts.Text = CallsText.Facts(call, call.Id == client.Id, DateTime.Now);
            var moved = work is { Active: false, Source.Error: not null };
            progress.Text = work switch
            {
                null or { State: "done", Error: null } when !moved => "",
                { State: "done" } when moved => FileText.Silent(work, playback: null),
                _ => FileText.Status(work!),
            };
            Show(progress, progress.Text != "");
            progress.SetResourceReference(TextBlock.ForegroundProperty, work is { State: "failed" } ? "Warning" : "Muted");
            var share = work == null ? null : FileText.Share(work);
            Show(track, share != null);
            (done.Width, rest.Width) = (new GridLength(share ?? 0, GridUnitType.Star), new GridLength(1 - (share ?? 0), GridUnitType.Star));

            open.IsEnabled = !client.Busy; // A line with progress is not dimmed: it is there to be read.
            if (call.Id == client.Id) open.SetResourceReference(BackgroundProperty, "Tint");
            else open.ClearValue(BackgroundProperty);
            AutomationProperties.SetName(open, string.Join(". ", new[] { name, progress.Text, facts.Text }.Where(text => text != "")));
            AutomationProperties.SetName(delete, $"Удалить: {name}");
            var focused = Keyboard.FocusedElement as Button;
            delete.IsEnabled = work is not { Active: true };
            var next = work == null ? FileAction.None : FileText.Action(work);
            action.Content = FileText.Name(next);
            AutomationProperties.SetName(action, $"{FileText.Name(next)}: {name}");
            AutomationProperties.SetName(find, $"Указать файл: {name}");
            Show(action, next != FileAction.None);
            Show(find, work != null && next != FileAction.Find && FileText.CanFind(work));
            if (focused != null && (focused == action || focused == find || focused == delete) &&
                (!focused.IsVisible || !focused.IsEnabled)) FocusOpen();
        }

        public void FocusOpen()
        {
            if (open.IsEnabled) open.Focus();
        }

        private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
