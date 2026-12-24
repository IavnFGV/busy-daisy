using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using HandySteno.Client;
using Path = System.Windows.Shapes.Path;

namespace HandySteno.Overlay;

/// <summary>The conversation: who said what, corrections of speakers and listening. Both windows show it.</summary>
public partial class FeedView : UserControl
{
    public static readonly DependencyProperty PlayableProperty =
        DependencyProperty.Register(nameof(Playable), typeof(bool), typeof(FeedView));

    private ContentPresenter? marked;
    private CallClient client = null!;
    private Listening listening = null!;
    private Action<Func<Task>> run = null!;
    private bool follow = true, resizing, trail = true;
    private int heard = -1;
    private ScrollViewer? scroll;
    private (string? Call, int Utterance, int Offset, double Top)? reading;
    private FeedRow? corrected;
    private UIElement? menuTarget;

    internal IReadOnlyList<FeedRow> RowsFor(GardenMark mark) => PlayerPlan.RowsForMark(client.Feed, mark.Pieces);

    public FeedView() => InitializeComponent();

    /// <summary>The sound of this call can be heard now.</summary>
    public bool Playable
    {
        get => (bool)GetValue(PlayableProperty);
        private set => SetValue(PlayableProperty, value);
    }

    internal bool MenuOpen => SpeakerPopup.IsOpen;

    /// <summary>The window has its own player: a time only moves the place, and there is no button to stop.</summary>
    internal bool HasBar { get; set; }

    internal void Use(CallClient value, Action<Func<Task>> command, Listening sound)
    {
        (client, run, listening) = (value, command, sound);
        FeedList.ItemsSource = client.Feed;
        client.FeedChanging += () => ((App)Application.Current).Guard(RememberPosition);
        listening.Changed += () => { Mark(); DrawButtons(); };
        listening.Moved += () => { Mark(); DrawButtons(); };
        listening.Jumped += () =>
        {
            trail = true;
            heard = -1; // The row is brought into view even if it is the same.
        };
        ((App)Application.Current).ThemeChanged += FeedList.Items.Refresh;
    }

    internal void CloseMenu() => SpeakerPopup.IsOpen = false;

    /// <summary>Another call is shown. A saved one is read from its beginning.</summary>
    internal void Reset(bool fromStart)
    {
        (follow, reading, trail) = (!fromStart, null, true);
        CloseMenu();
        if (fromStart) scroll?.ScrollToTop();
        DrawButtons();
    }

    /// <param name="loading">Something else is shown in place of the empty conversation.</param>
    internal void Draw(bool loading = false)
    {
        RefreshSearch();
        SystemDraft.Text = client.SystemDraft;
        MicDraft.Text = client.MicDraft;
        Show(SystemDraft, client.SystemDraft != "");
        Show(MicDraft, client.MicDraft != "");
        Show(EmptyText, client.Feed.Count == 0 && !loading);
        EmptyText.Text = client.Phase == Phase.Done ? Speech.Of("В этой записи нет речи.", "There is no speech in this recording.") : Speech.Of("Слушаю. Текст появится через пару секунд после фразы.", "Listening. The text appears a couple of seconds after a phrase.");
        // A ready record without speech says so in the empty conversation.
        if (client.Phase == Phase.Done && client.NoSpeech is { } reason)
            EmptyText.Text = NoSpeech.Window(reason) ?? EmptyText.Text;
        Playable = listening.Choice.Playable;
        DrawButtons();
    }

    /// <summary>The list measures its rows again after a change of size. That is not the reader scrolling.</summary>
    internal void Resized(bool still)
    {
        resizing = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (follow) scroll?.ScrollToEnd();
            resizing = still;
        }, DispatcherPriority.ContextIdle);
    }

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void DrawButtons()
    {
        Show(StopButton, !HasBar && listening.Playing);
        StopButton.Content = Speech.Of($"Остановить, {CallTime.Format(listening.Position)}", $"Stop, {CallTime.Format(listening.Position)}");
        Show(BackButton, HasBar && !trail && listening.Playing);
        Show(LatestButton, !follow && client.Busy);
    }

    // Listening

    /// <summary>A click on the time moves the place there. Without a player of its own it also starts the sound.</summary>
    private void JumpToRow(object sender, RoutedEventArgs e)
    {
        var row = (FeedRow)((Button)sender).DataContext;
        listening.Go(row.Start);
        if (!HasBar && !listening.Playing) listening.Play();
    }

    private void StopSound(object sender, RoutedEventArgs e) => listening.Stop();

    private void ReplyFlowerLoaded(object sender, RoutedEventArgs e) => DrawReplyFlower((RaySign)sender);

    private void ReplyFlowerChanged(object sender, DependencyPropertyChangedEventArgs e) => DrawReplyFlower((RaySign)sender);

    private void DrawReplyFlower(RaySign flower)
    {
        if (flower.DataContext is not FeedRow row || listening == null) return;
        var progress = listening.Placed ? Math.Clamp((listening.Position - row.Start) / Math.Max(.1, (row.End ?? row.Start) - row.Start), 0, 1) : 0;
        var speaker = row.Mine ? 0 : row.Part.Speaker;
        if (flower.State.Form == RaySignForm.Flower && flower.State.Progress == progress && flower.State.Speakers?[0].Speaker == speaker) return;
        flower.State = new RaySignState { Form = RaySignForm.Flower, Count = 18, Progress = progress, Speakers = [new(speaker, 1)] };
    }

    private void BackToSound(object sender, RoutedEventArgs e)
    {
        trail = true;
        heard = -1;
        Mark();
        DrawButtons();
    }

    // Scrolling by hand: the text stops following the sound until asked.
    private void WheeledByHand(object sender, MouseWheelEventArgs e) => LetGo();

    private void DraggedByHand(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e) => LetGo();

    private void LetGo()
    {
        if (!listening.Playing || !trail) return;
        trail = false;
        DrawButtons();
    }

    /// <summary>Follows the sound: the row heard now is tinted, and the text moves to it unless scrolled by hand.</summary>
    private void Mark()
    {
        if (!IsVisible) return;
        var before = heard;
        heard = listening.Placed ? PlayerPlan.Heard(client.Feed, listening.Position) : -1;
        if (heard >= 0 && heard != before && trail)
        {
            // While it sounds the text rides along; a place chosen in silence is only brought into view.
            if (HasBar && listening.Playing) GoTo(heard);
            else GoToHidden(heard);
        }
        var now = heard < 0 ? null : FeedList.ItemContainerGenerator.ContainerFromIndex(heard) as ContentPresenter;
        if (marked != null && marked != now) Paint(marked, false);
        if (now != null) Paint(now, true);
        marked = now;
        PaintFlowers(FeedList);

        void PaintFlowers(DependencyObject parent)
        {
            if (parent is RaySign { Name: "ReplyFlower" } flower) DrawReplyFlower(flower);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) PaintFlowers(VisualTreeHelper.GetChild(parent, i));
        }

        void Paint(ContentPresenter place, bool on)
        {
            if (Bubble(place) is not { } bubble) return;
            if (on) bubble.SetResourceReference(Border.BackgroundProperty, "Tint");
            else bubble.ClearValue(Border.BackgroundProperty);
        }
    }

    /// <summary>The list gives the same bubble to another row. The marks belong to the row, not to the bubble.</summary>
    private void RowChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        ((Border)sender).ClearValue(Border.BackgroundProperty);
        Remeasure((Border)sender);
    }

    /// <summary>
    /// New words make only their own text dirty, so the bubble would keep the height of its former row until the next layout.
    /// .NET 10 gives the rows other bubbles in every layout, and such a layout never ended (#228).
    /// </summary>
    private static void Remeasure(UIElement part)
    {
        part.InvalidateMeasure();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++)
            if (VisualTreeHelper.GetChild(part, i) is UIElement child) Remeasure(child);
    }

    private void GoToHidden(int index)
    {
        if (scroll != null && FeedList.ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter place &&
            place.TranslatePoint(default, scroll).Y is var top && top >= 0 && top + place.ActualHeight <= scroll.ViewportHeight) return;
        follow = false;
        GoTo(index);
    }

    /// <summary>Scrolls the conversation to the words of an item and marks them for a moment.</summary>
    internal void ShowWords(MinuteItem item)
    {
        if (client.FindRow(item.Utterance, item.Offset) is { } row) ShowRow(row);
    }

    internal void ShowRow(FeedRow row)
    {
        (follow, reading) = (false, null);
        Dispatcher.BeginInvoke(() =>
        {
            if (GoTo(client.Feed.IndexOf(row)) is not { } place || Bubble(place) is not { } bubble) return;
            var light = new SolidColorBrush(((SolidColorBrush)FindResource("Accent")).Color) { Opacity = 0.25 };
            var (holding, fading) = (TimeSpan.FromSeconds(MotionTimings.Seconds("words-hold")), TimeSpan.FromSeconds(MotionTimings.Seconds("words-fade")));
            // Animation off: the mark stays as long and goes at once, without fading.
            var fade = RayMotion.Current.Allows(RayRole.Morph)
                ? new DoubleAnimation(0, fading) { BeginTime = holding }
                : new DoubleAnimation(0, TimeSpan.Zero) { BeginTime = holding + fading };
            fade.Completed += (_, _) =>
            {
                if (ReferenceEquals(bubble.Background, light)) bubble.ClearValue(Border.BackgroundProperty);
            };
            bubble.Background = light;
            light.BeginAnimation(Brush.OpacityProperty, fade);
        }, DispatcherPriority.Loaded);
    }

    private ContentPresenter? GoTo(int index)
    {
        if (index < 0 || Find<VirtualizingStackPanel>(FeedList) is not { } list) return null;
        list.BringIndexIntoViewPublic(index);
        FeedList.UpdateLayout();
        if (FeedList.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter place || scroll == null) return null;
        // A row at the very edge is easy to miss.
        var top = place.TranslatePoint(default, scroll).Y;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + top - Math.Max(0, (scroll.ViewportHeight - place.ActualHeight) / 3));
        return place;
    }

    private Border? Bubble(ContentPresenter place) => FeedList.ItemTemplate.FindName("Bubble", place) as Border;

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child as T is { } found || (found = Find<T>(child)) != null) return found;
        }
        return null;
    }

    // Reading position: new text scrolls only when the end is already in view.

    private void RememberPosition()
    {
        if (reading != null || follow || scroll == null) return;
        for (var i = 0; i < client.Feed.Count; i++)
            if (FeedList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row &&
                row.TranslatePoint(default, scroll).Y is var top && top + row.ActualHeight > 0)
            {
                reading = (client.Feed[i].Call, client.Feed[i].Utterance, client.Feed[i].Part.Offset, top);
                Dispatcher.BeginInvoke(RestorePosition, DispatcherPriority.Loaded);
                return;
            }
    }

    private void RestorePosition()
    {
        if (reading is not { } was || scroll == null) return;
        reading = null;
        for (var i = client.Feed.Count - 1; i >= 0; i--)
        {
            if (client.Feed[i].Call != was.Call || client.Feed[i].Utterance != was.Utterance || client.Feed[i].Part.Offset > was.Offset) continue;
            if (FeedList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement now)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + now.TranslatePoint(default, scroll).Y - was.Top);
            return;
        }
    }

    private void FeedScrolled(object sender, ScrollChangedEventArgs e)
    {
        scroll = (ScrollViewer)sender;
        // A long way up shows rows not measured yet, so the height of the list changes together with the place.
        // New rows at the end change the height only.
        if (e is { ViewportHeightChange: 0, ViewportWidthChange: 0 } && (e.ExtentHeightChange == 0 || e.VerticalChange < 0) && !resizing)
            follow = scroll.VerticalOffset >= scroll.ScrollableHeight - 40;
        else if (follow)
            scroll.ScrollToEnd();
        DrawButtons();
        if (listening.Playing) Mark();
    }

    private void GoToLatest(object sender, RoutedEventArgs e)
    {
        follow = true;
        scroll?.ScrollToEnd();
        DrawButtons();
    }

    // Speaker menu

    private void OpenMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var row = (FeedRow)button.DataContext;
        OpenSpeakerMenu([row], this, button.TranslatePoint(default, this), button.RenderSize);
    }

    internal void OpenSpeakerMenu(IReadOnlyList<FeedRow> rows, UIElement target, Point at, Size size = default, Action? closed = null)
    {
        CloseMenu();
        var row = rows[0];
        corrected = row;
        menuTarget = target;
        if (closed != null)
        {
            EventHandler handler = null!;
            handler = (_, _) => { SpeakerPopup.Closed -= handler; closed(); };
            SpeakerPopup.Closed += handler;
        }
        var current = client.Speakers.FirstOrDefault(speaker => speaker.Id == row.Part.Speaker);
        var others = client.Speakers.Select((speaker, i) => (speaker, key: i < 9 ? $"{i + 1}" : ""))
            .Where(item => item.speaker != current).ToList();
        MenuItems.Children.Clear();
        if (client.ReadOnly || client.File is { State: not "done" })
        {
            AddTitle(Speech.Of("Распознавание ещё идёт, текст только для чтения. Собеседников можно будет назвать, когда файл распознается целиком.", "Transcribing is still going on, so the text is read-only. You can name the speakers when the whole file is done."));
            OpenMenuAt(target, at, size, null);
            return;
        }
        Control? first = null;
        if (current != null)
        {
            var name = new TextBox
            {
                Text = current.Name, MaxLength = 100, Height = 38 ,
            }.Sized("TextSize");
            AutomationProperties.SetName(name, Speech.Of("Имя собеседника", "Speaker’s name"));
            name.KeyDown += (_, key) =>
            {
                if (key.Key == Key.Enter && !string.IsNullOrWhiteSpace(name.Text))
                    Choose(() => client.RenameAsync(current.Id, name.Text));
            };
            MenuItems.Children.Add(name);
            AddTitle(Speech.Of("Enter изменит имя во всех репликах", "Enter changes the name in every phrase"));
            first = name;
        }
        if (client.File != null && current is { Id: not 0 })
            AddChoice(Speech.Of("Это я", "This is me"), 0, () => client.MarkMeAsync(current.Id));
        AddTitle(PlayerPlan.SpeakerMenuTitle(rows.Count));
        foreach (var (speaker, key) in others)
            AddChoice(speaker.Name, speaker.Id, () => AssignRows(rows, speaker.Id), key);
        AddChoice(Speech.Of("Новый собеседник", "New speaker"), null, () => AssignNewRows(rows));
        if (row.Part.Speaker != null) AddChoice(Speech.Of("Не знаю", "I don’t know"), null, () => AssignRows(rows, null));
        if (current != null && others.Count > 0)
        {
            AddTitle(Speech.Of("Это тот же человек, что и", "The same person as"));
            foreach (var (speaker, _) in others)
                AddChoice(speaker.Name, speaker.Id, () => client.MergeAsync(current.Id, speaker.Id));
        }
        OpenMenuAt(target, at, size, first ?? MenuItems.Children.OfType<Button>().First());
    }

    private async Task AssignRows(IReadOnlyList<FeedRow> rows, int? speaker)
    {
        foreach (var row in rows)
            await client.AssignAsync(row, speaker);
    }

    private async Task AssignNewRows(IReadOnlyList<FeedRow> rows)
    {
        var first = rows[0];
        if (!await client.AssignNewAsync(first) || rows.Count == 1) return;
        var updated = client.Feed.FirstOrDefault(row => row.Call == first.Call &&
            row.Utterance == first.Utterance && row.Part.Offset == first.Part.Offset);
        if (updated?.Part.Speaker is not int speaker || speaker == first.Part.Speaker)
            throw new CoreException(Speech.Of("Не удалось определить нового собеседника.", "Could not work out the new speaker."));
        await AssignRows(rows.Skip(1).ToArray(), speaker);
    }

    private void OpenMenuAt(UIElement target, Point at, Size size, Control? first)
    {
        // Rows are redrawn during the call, so the menu is tied to a place and not to the button.
        SpeakerPopup.PlacementTarget = target;
        SpeakerPopup.PlacementRectangle = new Rect(at, size);
        SpeakerPopup.IsOpen = true;
        if (first != null) Dispatcher.BeginInvoke(() => { first.Focus(); (first as TextBox)?.SelectAll(); }, DispatcherPriority.Input);
    }

    private void Choose(Func<Task> command)
    {
        SpeakerPopup.IsOpen = false;
        ReturnFocus();
        run(command);
    }

    /// <summary>The keyboard goes back to the row, which may have been drawn again while the menu was open.</summary>
    private void ReturnFocus()
    {
        if (menuTarget != this) { menuTarget?.Focus(); return; }
        if (corrected is not { } was || !Window.GetWindow(this)!.IsActive) return;
        var row = client.Feed.FirstOrDefault(row => row.Call == was.Call && row.Utterance == was.Utterance && row.Part.Offset == was.Part.Offset);
        if (row != null && FeedList.ItemContainerGenerator.ContainerFromItem(row) is ContentPresenter place &&
            FeedList.ItemTemplate.FindName("Who", place) is Button who && who.Focus()) return;
        scroll?.Focus();
    }

    private void AddTitle(string text)
    {
        var title = new TextBlock { Text = text, Margin = new Thickness(10, 8, 10, 2), TextWrapping = TextWrapping.Wrap }.Sized("NoteSize");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        MenuItems.Children.Add(title);
    }

    private void AddChoice(string label, int? speaker, Func<Task> command, string key = "")
    {
        var content = new DockPanel();
        var shortcut = new TextBlock { Text = key }.Sized("NoteSize");
        shortcut.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(shortcut, Dock.Right);
        content.Children.Add(shortcut);
        var mark = new Ellipse { Width = 10, Height = 10, Margin = new Thickness(0, 0, 8, 0) };
        mark.SetResourceReference(Shape.FillProperty, SpeakerBrush.Key(speaker));
        content.Children.Add(mark);
        content.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => Choose(command);
        MenuItems.Children.Add(button);
    }

    private void PopupKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        SpeakerPopup.IsOpen = false;
        ReturnFocus();
    }

    /// <summary>Ctrl+Z takes back a correction, a digit names the speaker of the row under the mouse.</summary>
    internal void Shortcut(KeyEventArgs e)
    {
        if (SpeakerPopup.IsOpen || client.ReadOnly || client.File is { State: not "done" }) return;
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            run(client.UndoAsync);
            e.Handled = true;
            return;
        }
        var number = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1
            : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (number < 0 || number >= client.Speakers.Count || Keyboard.Modifiers != ModifierKeys.None) return;
        if (IsMouseOver && Mouse.DirectlyOver is FrameworkElement { DataContext: FeedRow { Mine: false } row })
            run(() => client.AssignAsync(row, client.Speakers[number].Id));
    }
}
