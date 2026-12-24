using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>How the transcription of a file goes. Offers to open the result and never opens it itself.</summary>
public partial class FileBar : UserControl
{
    private CallClient client = null!;
    private FileDesk desk = null!;
    private Action<Func<Task>> run = null!;
    private FileWork? work;
    private bool reading;
    private string? told;

    public FileBar()
    {
        InitializeComponent();
        SuppressRepeats(this);
    }

    /// <summary>The user wants to read it. The window decides where.</summary>
    internal event Action<string>? Opening;

    /// <param name="reads">This window shows saved calls, so it also tells about the one shown.</param>
    internal void Use(CallClient value, FileDesk files, Action<Func<Task>> command, bool reads) =>
        (client, desk, run, reading) = (value, files, command, reads);

    /// <param name="allowed">There is room for the bar.</param>
    internal void Draw(bool allowed)
    {
        var playback = allowed && reading && client.File is { } file ? Soundtrack.Problem(file) : null;
        work = allowed ? desk.Subject(reading, playback) : null;
        Show(this, work != null);
        if (work == null) return;
        var shown = reading && work.Call == client.Id;
        NameText.Text = FileDesk.Name(work);
        var silent = shown && work.State == "done" ? FileText.Silent(work, playback) : null;
        var status = FileText.Status(work);
        StateText.Text = silent == null ? status : work.Error == null ? silent : $"{status}. {silent}";
        StateText.SetResourceReference(TextBlock.ForegroundProperty, work.State == "failed" ? "Warning" : "Muted");
        // The buttons of the player already show how the open recording goes.
        var inPlayer = shown && work.Active;
        Show(NameText, !inPlayer);
        DrawShare(inPlayer ? null : FileText.Share(work));

        var keyboard = IsKeyboardFocusWithin;
        var action = FileText.Action(work);
        ActionButton.Content = FileText.Name(action);
        Show(ActionButton, action != FileAction.None);
        Show(FindButton, action != FileAction.Find && FileText.CanFind(work));
        OpenButton.Content = work.State == "done" ? Speech.Of("Открыть", "Open") : Speech.Of("Открыть готовое", "Open what is ready");
        OpenButton.IsEnabled = !client.Busy;
        OpenButton.ToolTip = client.Busy ? Speech.Of("Можно будет после звонка", "You can do this after the call") : null;
        ToolTipService.SetShowOnDisabled(OpenButton, true);
        Show(OpenButton, !shown);
        Show(CloseButton, !work.Active);
        // The button under the keyboard may have gone together with the state.
        if (keyboard) Dispatcher.BeginInvoke(KeepFocus, DispatcherPriority.Input);

        // The screen reader hears about a new state, but not about every second.
        Announce.Changed(StateText, $"{work.Call} {work.State} {work.Stage}", ref told);
    }

    private void KeepFocus()
    {
        if (IsKeyboardFocusWithin || !IsVisible || Window.GetWindow(this) is not { IsActive: true }) return;
        new[] { OpenButton, ActionButton, FindButton, CloseButton }.FirstOrDefault(button => button is { IsVisible: true, IsEnabled: true })?.Focus();
    }

    private Brush? ink;

    private void DrawShare(double? share)
    {
        Show(Sign, share != null);
        if (share is not { } part) return;
        var accent = (Brush)FindResource("Accent");
        if (ink != accent) (ink, Sign.Content) = (accent, new ShareDaisy(accent, (Brush)FindResource("Line")));
        ((ShareDaisy)Sign.Content).Share = part;
    }

    private static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void Open(object sender, RoutedEventArgs e)
    {
        if (work?.Call is { } call) Opening?.Invoke(call);
    }

    private void Act(object sender, RoutedEventArgs e)
    {
        if (work is { Call: { } call }) Do(FileText.Action(work), call, client, desk, run, this);
    }

    private void Find(object sender, RoutedEventArgs e)
    {
        if (work?.Call is { } call && FileText.CanFind(work)) Do(FileAction.Find, call, client, desk, run, this);
    }

    internal static void SuppressRepeats(UIElement area)
    {
        area.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && e.ClickCount > 1) e.Handled = true;
        };
        area.PreviewKeyDown += (_, e) =>
        {
            if (e.IsRepeat && e.Key is Key.Enter or Key.Space) e.Handled = true;
        };
    }

    private void Dismiss(object sender, RoutedEventArgs e)
    {
        if (work != null) desk.Dismiss(work);
    }

    internal static void Do(FileAction action, string call, CallClient client, FileDesk desk, Action<Func<Task>> run, DependencyObject place)
    {
        switch (action)
        {
            case FileAction.Stop: run(() => desk.StopAsync(call, Environment.TickCount64)); break;
            case FileAction.Continue: run(() => desk.ContinueAsync(call, Environment.TickCount64, Native.GetDoubleClickTime())); break;
            case FileAction.Find:
                if (FilePicker.Pick(Window.GetWindow(place)!, Speech.Of("Где теперь исходный файл", "Where is the original file now")) is { } path) run(() => desk.FindAsync(call, path));
                break;
        }
    }
}
