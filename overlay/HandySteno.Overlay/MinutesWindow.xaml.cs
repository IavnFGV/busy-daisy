using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>An ordinary window for reading: the minutes, the conversation beside them, and the calls recorded before.</summary>
public partial class MinutesWindow : Window
{
    private readonly App app = (App)Application.Current;
    private readonly CallClient client;
    private readonly Listening listening;
    private readonly Func<bool> starting;
    private readonly DispatcherTimer failureTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private string failure = "";
    private string? shown;
    private bool calls, talk = true, ending;

    internal MinutesWindow(CallClient client, Listening listening, FileDesk files, Action<Button> connect, Func<bool> starting)
    {
        (this.client, this.listening) = (client, listening);
        this.starting = starting;
        InitializeComponent();
        Feed.Use(client, Run, listening);
        Feed.HasBar = true;
        MinutesList.Use(client, Run, listening);
        MinutesList.Chosen += ShowWords;
        Player.Use(listening, client);
        CallsPage.Use(client, Run, listening, files);
        CallsPage.Opened += () => ShowPage(false);
        files.Changed += Draw;
        FileStrip.Use(client, files, Run, reads: true);
        FileStrip.Opening += CallsPage.Open;
        FilePicker.AcceptDrops(Frame, path => Run(() => files.ImportAsync(path)), Fail);
        Strip.Use(client, Run);
        Strip.Connect += connect;
        listening.Failed += message => { if (IsVisible) Fail(message); };
        failureTimer.Tick += (_, _) => Fail("");
        client.PropertyChanged += (_, _) => app.Guard(Draw);
        app.ThemeChanged += Draw;
        IsVisibleChanged += (_, _) => RefreshArchive();
        StateChanged += (_, _) =>
        {
            DrawSize();
            RefreshArchive();
        };
        if (app.Options.MinutesWindow is { } place)
        {
            (Width, Height, talk) = (Math.Max(MinWidth, place.Width), Math.Max(MinHeight, place.Height), place.Talk);
            // The header must be within reach, also when a monitor has been taken away.
            if (Native.Reachable(new Rect(place.Left, place.Top, Width, 52))) (Left, Top) = (place.Left, place.Top);
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (place.Maximized) WindowState = WindowState.Maximized;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            (Width, Height) = (Math.Min(Width, area.Width - 40), Math.Min(Height, area.Height - 40));
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        DrawSize();
    }

    internal void Open(bool calls)
    {
        ShowPage(calls);
        Show();
        DrawSize();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    internal void CloseForGood()
    {
        ending = true;
        listening.CloseVideo();
        SavePlace();
        Close();
    }

    // Drawing

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPage(bool list)
    {
        calls = list || client.Phase == Phase.Idle;
        if (calls) CallsPage.Begin();
        Draw();
    }

    internal void RefreshArchive() =>
        CallsPage.Refresh(calls && IsVisible && WindowState != WindowState.Minimized, starting());

    private void Draw()
    {
        if (shown != client.Id)
        {
            shown = client.Id;
            listening.Follow();
            MinutesList.Reset();
            Feed.Reset(fromStart: client.Past);
            if (client.Id == null) calls = true;
            else if (client.Busy) calls = false; // A new recording has begun.
        }
        var present = client.Phase != Phase.Idle;
        Show(RecordDot, client.Phase is Phase.Loading or Phase.Live && !client.CoreLost);
        TitleText.Text = calls ? "Звонки" : "Протокол";
        WhenText.Text = client.Busy ? CallTime.Format(client.Elapsed.TotalSeconds)
            : (client.File?.Source is { } source ? source.Name + ", " : client.Started is { } started ? CallsText.Title(started, DateTime.Now) + ", " : "") + CallsText.Length((int)client.Elapsed.TotalSeconds);
        Show(WhenText, !calls);
        CallsButton.Content = calls ? client.File != null ? "Вернуться к записи" : "Вернуться к звонку" : "Все звонки";
        Show(CallsButton, calls ? present : client.Recordings != null);
        TalkButton.Content = talk ? "Скрыть разговор" : "Показать разговор";
        Show(TalkButton, !calls);
        Show(CopyButton, !calls && client.MinuteItems.Count > 0);
        CopyButton.Style = (Style)FindResource(client.Phase == Phase.Done ? "Primary" : typeof(Button));
        Show(CallPage, !calls);
        Show(CallsPage, calls);
        Show(Strip, !calls && present);
        // While a call is recorded the player is not there at all: nothing may sound then.
        Show(Player, !calls && client.Phase == Phase.Done);
        Player.Draw();
        Show(Talk, talk);
        TalkColumn.Width = new GridLength(talk ? 1 : 0, GridUnitType.Star);
        Show(UndoButton, client.CanUndo);
        Show(FolderButton, client.Phase == Phase.Done && client.Folder != null);
        Show(CopyTalkButton, client.Feed.Count > 0);
        Feed.Draw();
        MinutesList.Draw();
        Strip.Draw();
        FileStrip.Draw(!calls);
        if (calls) CallsPage.Draw();
        var problem = failure != "" ? failure
            : client.CoreLost && !ending ? "Обработка остановилась. Перезапустите программу."
            : string.Join("\n", client.Past ? client.Notices.Select(notice => notice.Message) : []);
        ProblemText.Text = problem;
        Show(Problems, problem != "");
        RefreshArchive();
    }

    private void DrawSize()
    {
        var large = WindowState == WindowState.Maximized;
        // Windows puts the edge of a maximized window outside the screen.
        Frame.Margin = large ? Native.HiddenEdge(this) : default;
        SizeIcon.Data = Geometry.Parse(large ? "M0,3 H7 V10 H0 Z M3,3 V0 H10 V7 H7" : "M0,0 H10 V10 H0 Z");
        SizeButton.ToolTip = large ? "Вернуть размер" : "Развернуть";
        AutomationProperties.SetName(SizeButton, (string)SizeButton.ToolTip);
    }

    private async void Run(Func<Task> command)
    {
        try
        {
            await command();
            if (failure != "") Fail("");
        }
        catch (CoreException error) { Fail(error.Message); }
    }

    private void Fail(string message)
    {
        failure = message;
        failureTimer.Stop();
        if (message != "") failureTimer.Start();
        Draw();
    }

    // Actions

    private void ShowWords(MinuteItem item)
    {
        if (!talk) SetTalk(true);
        Feed.ShowWords(item);
        if (listening.Choice.Playable && client.FindRow(item.Utterance, item.Offset) is { } row) listening.Go(row.Part.Start);
    }

    private void SwitchPage(object sender, RoutedEventArgs e) => ShowPage(!calls);

    private void SwitchTalk(object sender, RoutedEventArgs e) => SetTalk(!talk);

    private void SetTalk(bool value)
    {
        talk = value;
        Feed.CloseMenu();
        Draw();
        SavePlace();
    }

    private void Undo(object sender, RoutedEventArgs e) => Run(client.UndoAsync);

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (Strip.MenuOpen || MinutesList.Editing || Feed.MenuOpen || CopyChoices.IsOpen || calls || client.Phase == Phase.Idle) return;
        if (Listen(e)) e.Handled = true;
        else Feed.Shortcut(e);
    }

    /// <summary>Space plays and pauses, arrows move by 5 seconds. Typing and the buttons of the header keep their keys.</summary>
    private bool Listen(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || !Player.IsVisible || !listening.Choice.Playable) return false;
        if (Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem) return false;
        var focused = Keyboard.FocusedElement as DependencyObject;
        var ours = focused == null || focused == this || Within(focused, Feed) || Within(focused, MinutesList) || Within(focused, Player);
        switch (e.Key)
        {
            case Key.Space when ours:
                listening.Toggle();
                return true;
            case Key.Left or Key.Right when ours:
                listening.Nudge(e.Key == Key.Left ? -1 : 1);
                return true;
            default:
                return false;
        }
    }

    private static bool Within(DependencyObject element, DependencyObject parent)
    {
        for (var at = element; at != null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            if (at == parent) return true;
        return false;
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(client.Folder))
            Process.Start(new ProcessStartInfo(client.Folder) { UseShellExecute = true })?.Dispose();
        else Fail("Папка записи не найдена.");
    }

    private void CopyMinutes(object sender, RoutedEventArgs e) => Copy(MinutesText.Copy(client.MinuteItems), CopyButton, "Скопировать протокол");

    private void OpenCopyMenu(object sender, RoutedEventArgs e)
    {
        CopyChoices.IsOpen = true;
        Dispatcher.BeginInvoke(() => CopyForAiButton.Focus(), DispatcherPriority.Input);
    }

    private void CopyMenuKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        CopyChoices.IsOpen = false;
        CopyTalkButton.Focus();
    }

    private void CopyTalk(object sender, RoutedEventArgs e) => CopyFromMenu(MinutesText.Copy(client.Feed));

    private void CopyForAi(object sender, RoutedEventArgs e) => CopyFromMenu(
        MinutesText.ForAi(client.File == null ? client.Started : null, client.Elapsed.TotalSeconds, client.Speakers, client.MinuteItems, client.Feed));

    private void CopyFromMenu(string text)
    {
        CopyChoices.IsOpen = false;
        Copy(text, CopyTalkButton, "Скопировать");
    }

    internal static async void Copy(string text, Button button, string name)
    {
        try
        {
            Clipboard.SetText(text);
            button.Content = "Скопировано";
        }
        catch (ExternalException) { button.Content = "Не удалось"; }
        await Task.Delay(1500);
        button.Content = name;
    }

    // Window

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void SwitchSize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void SavePlace()
    {
        var place = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (place.IsEmpty || !double.IsFinite(place.Left) || !double.IsFinite(place.Top)) return; // It was never shown.
        app.SaveOptions(app.Options with
        {
            MinutesWindow = new(place.Left, place.Top, place.Width, place.Height, WindowState == WindowState.Maximized, talk),
        });
    }

    /// <summary>Closing only hides the window: the recording and the minutes go on.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (ending) return;
        e.Cancel = true;
        listening.Stop();
        MinutesList.CloseEditor();
        Feed.CloseMenu();
        Strip.CloseMenu();
        CopyChoices.IsOpen = false;
        SavePlace();
        Dispatcher.BeginInvoke(Hide);
    }
}
