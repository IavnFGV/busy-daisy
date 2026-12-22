using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>The people of the shown recording, beside it: whose voice it is, their name, one person or two.</summary>
public partial class SpeakersWindow : Window
{
    private readonly CallClient client;
    private readonly Listening listening;
    private readonly Action<Func<Task>> run;
    private readonly string? call;
    private readonly Dictionary<int, (ShareDaisy Daisy, TextBlock Share)> rows = [];
    private string? drawn, told;
    private ShareDaisy? working;
    private Point ownerPlace;

    internal SpeakersWindow(CallClient client, Listening listening, Action<Func<Task>> run)
    {
        InitializeComponent();
        (this.client, this.listening, this.run, call) = (client, listening, run, client.Id);
        Header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Draw();
    }

    /// <summary>Beside the recording, or over its right edge when there is no room.</summary>
    internal void OpenBeside(Window owner)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var area = SystemParameters.WorkArea;
        var place = owner.WindowState == WindowState.Normal ? new Rect(owner.Left, owner.Top, owner.ActualWidth, owner.ActualHeight) : area;
        // The work area is the one of the main screen: on another one the window just stands inside its owner.
        var room = area.Contains(place.TopLeft) && place.Right + 8 + Width <= area.Right;
        Left = room ? place.Right + 8 : place.Right - Width - 16;
        Top = place.Top + 60;
        ownerPlace = new(owner.Left, owner.Top);
        void Follow(object? sender, EventArgs e)
        {
            if (owner.WindowState == WindowState.Normal)
            {
                Left += owner.Left - ownerPlace.X;
                Top += owner.Top - ownerPlace.Y;
            }
            ownerPlace = new(owner.Left, owner.Top);
        }
        owner.LocationChanged += Follow;
        Closed += (_, _) => owner.LocationChanged -= Follow;
        Show();
    }

    internal void Draw()
    {
        if (client.Id != call) { Close(); return; }
        var progress = SpeakersPlan.Progress(client);
        DrawWork(progress);
        var lines = SpeakersPlan.Lines(client.Feed, client.Speakers);
        var editable = progress == null && !client.Busy;
        UndoButton.Visibility = client.CanUndo && editable ? Visibility.Visible : Visibility.Hidden;
        // The voices of a call are told apart while it goes; only a file can be listened to again.
        AgainButton.Visibility = client.File != null && editable ? Visibility.Visible : Visibility.Collapsed;
        Bottom.Visibility = UndoButton.IsVisible || UndoButton.Visibility == Visibility.Visible || AgainButton.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        // A name being typed stays: rows are built again only when people change.
        var now = string.Join("\n", lines.Select(line => $"{line.Id}|{line.Name}|{line.Longest}")) + editable + client.File?.State;
        if (now != drawn)
        {
            drawn = now;
            Build(lines, editable);
        }
        foreach (var line in lines)
            if (rows.TryGetValue(line.Id ?? int.MinValue, out var row))
            {
                row.Daisy.Share = line.Share;
                row.Share.Text = $"{Math.Round(line.Share * 100)} %";
            }
    }

    private void DrawWork(double? progress)
    {
        Work.Visibility = progress == null ? Visibility.Collapsed : Visibility.Visible;
        if (progress is not { } share) return;
        WorkSign.Content = working ??= new ShareDaisy((Brush)FindResource("Accent"), (Brush)FindResource("Line"));
        working.Share = share;
        var waits = client.Works[(client.Id!, "speakers")].State == "queued";
        WorkShare.Text = waits ? "Ждёт очереди" : $"{Math.Round(share * 100)} %";
        WorkText.Text = "Слушаем голоса. Прежние имена пока на месте.";
        if (client.Speakers.Count == 0) WorkText.Text = "Слушаем голоса.";
        Announce.Changed(WorkText, WorkText.Text, ref told);
    }

    private void Build(IReadOnlyList<SpeakerLine> lines, bool editable)
    {
        People.Children.Clear();
        rows.Clear();
        if (lines.Count == 0) People.Children.Add(Small("Пока никого не услышали.", new(0, 8, 0, 12)));
        foreach (var line in lines) People.Children.Add(Row(line, lines, editable));
    }

    private Border Row(SpeakerLine line, IReadOnlyList<SpeakerLine> lines, bool editable)
    {
        var grid = new Grid { Margin = new(0, 8, 0, 6) };
        foreach (var width in new[] { new GridLength(48), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.ColumnDefinitions.Add(new() { Width = width });
        grid.RowDefinitions.Add(new());
        grid.RowDefinitions.Add(new());
        var ink = line.Id is { } color ? SpeakerBrush.Find(color) : (Brush)FindResource("Muted");
        var daisy = new ShareDaisy(ink, (Brush)FindResource("Line")) { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Left };
        grid.Children.Add(daisy);
        var share = Small("", new(8, 0, 0, 0));
        share.ToolTip = "Доля речи в записи";
        share.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(share, 2);
        grid.Children.Add(share);
        rows[line.Id ?? int.MinValue] = (daisy, share);

        FrameworkElement name = line is { Id: { } id, Mine: false } && editable ? NameBox(id, line.Name)
            : new TextBlock { Text = line.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var acts = new WrapPanel();
        if (line.Longest is { } start)
            acts.Children.Add(Act("Послушать", $"Послушать: {line.Name}", _ => { listening.Go(start); if (!listening.Playing) listening.Play(); }));
        if (line is { Id: { } own, Mine: false } && editable)
        {
            if (client.File != null) acts.Children.Add(Act("Это я", $"Это я: {line.Name}", _ => run(() => client.MarkMeAsync(own))));
            var others = lines.Where(other => other is { Id: not (null or 0) } && other.Id != own).ToArray();
            if (others.Length > 0) acts.Children.Add(Act("Это тот же, что…", $"Объединить: {line.Name}", button =>
            {
                var menu = ContextMenus.ForButton(button);
                foreach (var other in others)
                {
                    var item = new MenuItem { Header = other.Name };
                    item.Click += (_, _) => run(() => client.MergeAsync(own, other.Id!.Value));
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            }));
        }
        Grid.SetRow(acts, 1);
        Grid.SetColumn(acts, 1);
        Grid.SetColumnSpan(acts, 2);
        grid.Children.Add(acts);
        var frame = new Border { BorderThickness = new(0, 1, 0, 0), Child = grid };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        return frame;
    }

    private TextBox NameBox(int id, string name)
    {
        var box = new TextBox { Text = name, MaxLength = 100, Style = (Style)FindResource("Field"), TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, ToolTip = "Enter изменит имя во всех репликах" };
        AutomationProperties.SetName(box, "Имя собеседника");
        void Save()
        {
            var text = box.Text.Trim();
            if (text.Length == 0) box.Text = name;
            else if (text != name) run(() => client.RenameAsync(id, text));
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Save(); e.Handled = true; } };
        box.LostKeyboardFocus += (_, _) => { if (box.IsLoaded) Save(); };
        return box;
    }

    private Button Act(string text, string name, Action<Button> click)
    {
        var button = new Button { Content = text, FontSize = 13, Padding = new(8, 0, 8, 0), MinHeight = 32, MinWidth = 0, Style = (Style)FindResource("Quiet") };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click(button);
        return button;
    }

    private static TextBlock Small(string text, Thickness margin)
    {
        var block = new TextBlock { Text = text, FontSize = 13, Margin = margin };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return block;
    }

    private void Undo(object sender, RoutedEventArgs e) => run(client.UndoAsync);
    private void Again(object sender, RoutedEventArgs e) { if (call is { } id) run(() => client.FindSpeakersAsync(id)); }
    private void Stop(object sender, RoutedEventArgs e) { if (call is { } id) run(() => client.PauseFileAsync(id)); }
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
}
