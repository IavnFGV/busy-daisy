using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HandySteno.Client;
using Microsoft.Win32;

namespace HandySteno.Overlay;

/// <summary>An ordinary window for reading: the minutes, the conversation beside them, and the calls recorded before.</summary>
public partial class MinutesWindow : Window
{
    private readonly App app = (App)Application.Current;
    private readonly CallClient client;
    private readonly Listening listening;
    private readonly Func<bool> starting;
    internal Action? PrepareCall { get; set; }
    internal Action? RecordsShown { get; set; }
    internal Action? VisibilityChanged { get; set; }
    internal Action<Button>? SettingsOpening { get; set; }
    internal Func<Rect?>? TrayTarget { get; set; }
    private readonly DispatcherTimer failureTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer hintTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer finishTimer = new() { Interval = TimeSpan.FromSeconds(.8) };
    private readonly DispatcherTimer liveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer savedTimer = new() { Interval = TimeSpan.FromSeconds(LiveCallUi.NoticeSeconds) };
    private readonly FileDesk files;
    private readonly RecordingWindows? separate;
    internal Action? BackToLibrary { get; set; }
    internal Func<Task>? CloseDetached { get; set; }
    /// <summary>A detached record: close its window back into the row, then delete the row.</summary>
    internal Func<Task>? DeleteDetached { get; set; }
    private string failure = "";
    private string? shown, liveCall, savedCall;
    private bool calls, talk = true, ending, focusHeading, leaving;
    // A recording that is still recognised: its text is read anyway, the page of progress was shown, it has just become ready.
    private string? reading, intakeShown, finishing;
    // The ring of a row that is being opened, where it flies from.
    private (string Call, Point Center, double Radius, RaySignState State)? flying;
    // Where the open record unrolled from, so it can roll back into its row (transition 19).
    private (string Call, Point Center, double Radius)? unrolledFrom;
    private string? hintTold, searchTold, recoveredTold, readOnlyTold, careTold;
    private Care? care, carePressed;

    internal MinutesWindow(CallClient client, Listening listening, FileDesk files, Action<Button> connect, Func<bool> starting)
    {
        (this.client, this.listening, this.files) = (client, listening, files);
        this.starting = starting;
        InitializeComponent();
        WindowFrame.Follow(this);
        // Back to the list: Alt+Left and the back button of a mouse, as in Explorer.
        PreviewKeyDown += (_, e) =>
        {
            if (e.SystemKey != Key.Left || Keyboard.Modifiers != ModifierKeys.Alt || BackButton.Visibility != Visibility.Visible) return;
            e.Handled = true;
            SwitchPage(BackButton, new RoutedEventArgs());
        };
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.XButton1 || BackButton.Visibility != Visibility.Visible) return;
            e.Handled = true;
            SwitchPage(BackButton, new RoutedEventArgs());
        };
        Feed.Use(client, Run, listening);
        Feed.HasBar = true;
        listening.SpeakerFeed = Feed;
        Feed.SearchChanged += (index, count) =>
        {
            SearchCount.Text = SearchBox.Text.Length == 0 ? "" : count == 0 ? Speech.Text("minutes.not-found") : Speech.Text("common.of", index + 1, count);
            Announce.Changed(SearchCount, SearchCount.Text, ref searchTold);
        };
        SizeChanged += (_, _) => DrawReadingLayout();
        MinutesList.Use(client, Run, listening);
        MinutesList.Chosen += ShowWords;
        Player.Run = Run;
        Player.ShowRow = ShowReply;
        Player.RecordTitle = RecordTitle;
        Player.Use(listening, client);
        CallsPage.Use(client, Run, listening, files);
        CallsPage.Opened += ShowRecord;
        CallsPage.Opening += (call, sign, state) =>
        {
            var center = sign.TranslatePoint(new Point(sign.ActualWidth / 2, sign.ActualHeight / 2), Flight);
            flying = (call, center, GrassUnroll.RowRadius(sign.ActualWidth), state);
        };
        CallsPage.Picked += paths => Import(new(paths, []));
        if (!client.Detached)
        {
            separate = new RecordingWindows(this, client, listening, starting);
            CallsPage.IsSeparate = separate.Contains;
            CallsPage.OpenSeparate = separate.Open;
            CallsPage.CloseSeparate = separate.Close;
            CallsPage.MinutesAsked = ComposeMinutes;
        }
        Intake.Use(client, files, Run);
        Intake.Reading += () =>
        {
            reading = client.Id;
            focusHeading = true;
            Draw();
        };
        Flight.Moved += p =>
        {
            Player.Opacity = Flight.Unrolling ? GrassUnroll.PlayerShown(p) : Flight.Flying ? (p >= 1 ? 1 : 0) : p;
            Player.Garden.Sheltered = Flight.Flying;
        };
        hintTimer.Tick += (_, _) => Say(null);
        finishTimer.Tick += (_, _) => app.Guard(Finished);
        liveTimer.Tick += (_, _) => app.Guard(DrawLive);
        savedTimer.Tick += (_, _) => HideSavedNotice();
        files.Changed += Draw;
        FileStrip.Use(client, files, Run, reads: true);
        FileStrip.Opening += call => CallsPage.Open(call);
        FilePicker.AcceptDrops(Frame, choice => Import(choice), Fail);
        Strip.Use(client, Run);
        Strip.Connect += connect;
        listening.Failed += message => { if (IsVisible) Fail(message); };
        failureTimer.Tick += (_, _) => Fail("");
        client.PropertyChanged += (_, _) => app.Guard(Draw);
        client.WorkChanged += OnStageWork;
        app.ThemeChanged += Draw;
        this.FollowLanguage(() =>
        {
            DrawSize();
            DrawProjectSheet();
            if (client.Detached) Run(client.ChangeLanguageAsync); // The call window tells the shared client.
        });
        Closed += (_, _) => { client.WorkChanged -= OnStageWork; app.ThemeChanged -= Draw; files.Changed -= Draw; failureTimer.Stop(); hintTimer.Stop(); finishTimer.Stop(); };
        IsVisibleChanged += (_, _) => { RefreshArchive(); VisibilityChanged?.Invoke(); };
        StateChanged += (_, _) =>
        {
            DrawSize();
            RefreshArchive();
            VisibilityChanged?.Invoke();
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
        Restore();
    }

    internal bool RaiseDetached(string id) => separate?.Raise(id) == true;
    internal void StopDetachedSound() => separate?.StopSound();

    internal void RefreshDetachedPlayback()
    {
        listening.Follow();
        Player.Draw();
        Show(DetachedSign, !listening.Choice.Playable);
    }

    internal bool DetachedTrack => WindowState != WindowState.Minimized && Player.Seek.IsVisible && Track() != null;

    private bool UnrollReady => PlayerPlan.PlaysUnroll(client.Loudness);
    private Point? WaitingLanding() => Player.Garden.IsVisible ? Player.Garden.TranslatePoint(Player.Garden.WaitingCenter, Flight) : null;

    internal Rect? DetachedLanding()
    {
        if (!DetachedTrack) return DesktopFlight.ScreenBounds(DetachedSign);
        var waiting = !UnrollReady ? WaitingLanding() : null;
        var center = Flight.PointToScreen(waiting ?? new Point(Flight.ActualWidth / 2, Flight.ActualHeight / 2));
        var dpi = VisualTreeHelper.GetDpi(Flight);
        var radius = waiting.HasValue ? 8 : 30;
        return new Rect(center.X - radius * dpi.DpiScaleX, center.Y - radius * dpi.DpiScaleY, radius * 2 * dpi.DpiScaleX, radius * 2 * dpi.DpiScaleY);
    }

    internal async Task DetachedUnroll(bool reverse)
    {
        if (!DetachedTrack || !UnrollReady || !RayMotion.Current.Allows(RayRole.Morph))
        {
            // The player was hidden for an unroll that will not come (animation turned off on the way).
            if (!reverse) Player.Opacity = 1;
            return;
        }
        Flight.Start(new Point(Flight.ActualWidth / 2, Flight.ActualHeight / 2), GrassUnroll.RowRadius(60),
            Shelf.Speakers(client.Parts), Grass, reverse, KnobAt);
        await Flight.Completion;
        if (reverse && RayMotion.Current.Allows(RayRole.Morph)) Player.Opacity = 0;
    }

    /// <summary>The player as the unroll's first frame has it, drawn while the window is still unseen.</summary>
    internal void HideTrackForUnroll()
    {
        if (DetachedTrack && UnrollReady && RayMotion.Current.Allows(RayRole.Morph)) Player.Opacity = GrassUnroll.PlayerShown(0);
    }

    internal void PrepareDetached()
    {
        ShowPage(false);
        Show();
        UpdateLayout();
    }

    internal void Restore()
    {
        Native.ShowDrawn(this);
        DrawSize();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    internal async Task CallSaved(Window callWindow, VoiceRing ring, MeetingMinutesWindow? meeting, Action hideCall)
    {
        var saved = liveCall ?? client.Id;
        if (saved == null) return;
        if (LiveCallUi.DecideAfterSave(IsVisible, calls, client.Id, saved) == LiveCallUi.SavedCallChoice.Notice)
        {
            ShowSavedNotice(saved);
            await FadeSavedCall(callWindow);
            hideCall();
            return;
        }

        HideSavedNotice();
        if (RayMotion.Current.Allows(RayRole.Morph) && DesktopFlight.RingBounds(ring) is { } source)
        {
            var bounds = DesktopFlight.ScreenBounds(callWindow);
            var preview = DesktopFlight.Capture(callWindow, ring);
            Open(calls: true);
            try { await client.ListCallsAsync(); }
            catch (CoreException) { /* The record can still open without its row. */ }
            if (CallsPage.ReturnSign(saved) is { } sign && DesktopFlight.ScreenBounds(sign) is { } destination)
            {
                var state = new RaySignState { Speakers = Shelf.Speakers(client.Parts) };
                sign.Opacity = 0;
                try
                {
                    hideCall();
                    await DesktopFlight.Play(destination, bounds, source, preview, reverse: true, state: state, savedRing: true);
                }
                finally { sign.Opacity = 1; }
                var center = sign.TranslatePoint(new Point(sign.ActualWidth / 2, sign.ActualHeight / 2), Flight);
                flying = (saved, center, GrassUnroll.RowRadius(sign.ActualWidth), state);
            }
        }
        hideCall();
        if (client.Id != saved)
        {
            listening.Stop();
            await client.OpenCallAsync(saved);
        }
        ShowRecord();
        Restore();
        UpdateLayout();
        if (meeting is { IsVisible: true } && RayMotion.Current.Allows(RayRole.Morph))
        {
            // Wide records have a protocol pane in place of its tab.
            var target = DesktopFlight.ScreenBounds(ProtocolTab) ?? DesktopFlight.ScreenBounds(MinutesList);
            if (target is { } pane && !ProtocolTab.IsVisible)
                target = new Rect(pane.X, pane.Y, Math.Min(pane.Width, 100), Math.Min(pane.Height, 40));
            var from = DesktopFlight.ScreenBounds(meeting);
            var image = DesktopFlight.CaptureElement((FrameworkElement)meeting.Content);
            meeting.Hide();
            await DesktopFlight.Play(target, from, preview: image, reverse: true, panelOnly: true);
        }
    }

    private static async Task FadeSavedCall(Window window)
    {
        if (!window.IsVisible || !RayMotion.Current.Allows(RayRole.Morph)) return;
        var opacity = window.Opacity;
        var watch = Stopwatch.StartNew();
        try
        {
            while (RayMotion.Current.Allows(RayRole.Morph))
            {
                var t = Math.Min(1, watch.Elapsed.TotalMilliseconds / 250);
                window.Opacity = opacity * CallFinaleMotion.Fade(t);
                if (t >= 1) break;
                await Task.Delay(16);
            }
            window.Hide();
        }
        finally { window.Opacity = opacity; }
    }

    private void ShowLiveCall(object sender, RoutedEventArgs e) => PrepareCall?.Invoke();

    private void DrawLive()
    {
        var visible = LiveCallUi.ShowsButton(client.Phase, calls);
        if (visible)
        {
            var text = LiveCallUi.RunningText(client.Elapsed);
            LiveCallText.Text = text;
            AutomationProperties.SetName(LiveCallButton, text);
            if (!liveTimer.IsEnabled) liveTimer.Start();
        }
        else
        {
            liveTimer.Stop();
        }
        Show(LiveCallButton, visible);
    }

    private void ShowSavedCall(string saved)
    {
        if (client.Id == saved)
        {
            Open(calls: false);
            return;
        }
        Run(async () =>
        {
            listening.Stop();
            await client.OpenCallAsync(saved);
            if (!IsVisible) Open(calls: false);
            ShowRecord();
        });
    }

    private void ShowSavedNotice(string saved)
    {
        // #94 transition 12/13/56
        savedCall = saved;
        SavedNotice.Margin = new Thickness(0, 0, 0, Player.IsVisible ? 78 : 18);
        SavedNotice.Visibility = Visibility.Visible;
        // LiveSetting alone is silent in WPF: the screen reader needs the event.
        (UIElementAutomationPeer.FromElement(SavedNotice) ?? UIElementAutomationPeer.CreatePeerForElement(SavedNotice))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        savedTimer.Stop();
        savedTimer.Start();
    }

    private void HideSavedNotice()
    {
        savedTimer.Stop();
        savedCall = null;
        SavedNotice.Visibility = Visibility.Collapsed;
    }

    private void OpenSavedCall(object sender, RoutedEventArgs e)
    {
        if (savedCall is not { } saved) return;
        HideSavedNotice();
        ShowSavedCall(saved);
    }

    private void NewCall(object sender, RoutedEventArgs e) => PrepareCall?.Invoke();
    private void PickFile(object sender, RoutedEventArgs e)
    {
        if (FilePicker.PickMany(this) is { Count: > 0 } paths) Import(new(paths, []));
    }
    internal void FocusFileButton() => OpenFileButton.Focus();
    internal void SetUpdateDot(bool newer) => SettingsWindow.UpdateDot(SettingsButton, NewDot, newer);

    private void OpenSettings(object sender, RoutedEventArgs e) => SettingsOpening?.Invoke((Button)sender);

    internal void CloseForGood()
    {
        ending = true;
        CloseProtocolWindow();
        Flight.Stop();
        separate?.Dispose();
        listening.CloseVideo();
        if (!client.Detached) SavePlace();
        Close();
    }

    // Drawing

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void ShowPage(bool list)
    {
        if (list && sheetProject != null) CloseProjectOrder();
        calls = list || client.Phase == Phase.Idle;
        // The record leaves the window, so does its sound. A separate window has its own player and keeps playing.
        if (calls && listening.Playing) listening.Pause();
        if (calls) CallsPage.Begin();
        Draw();
    }

    /// <summary>A recording has been opened: the keyboard goes to its name, not to a button that stops the work.</summary>
    private void ShowRecord()
    {
        focusHeading = true;
        ShowPage(false);
    }

    /// <summary>
    /// Files from the window of Windows or dragged in. One is opened at once and nothing is asked; several wait in the
    /// list with a line about them; a file opened before opens its earlier recording.
    /// </summary>
    /// <param name="show">The window may come forward. During a call the files only wait in the queue.</param>
    internal void Import(FileChoice choice, bool show = true) => Run(async () =>
    {
        var outcome = await files.ImportAsync(choice);
        if (outcome.Open is { } call)
        {
            if (outcome.Notice != null) Say(outcome.Notice);
            if (!show || client.Busy || separate?.Raise(call) == true) return;
            listening.Stop();
            await client.OpenCallAsync(call);
            if (!IsVisible) Open(calls: false);
            ShowRecord();
        }
        else if (outcome.Strip != null)
        {
            CallsPage.Fresh(files.LastImported, files.LastFolder);
            CallsPage.ShowAdded(outcome.Strip);
            if (show) ShowPage(true);
        }
        else if (outcome.Notice != null) Fail(outcome.Notice);
    });

    internal void ShowAdded(string text)
    {
        CallsPage.Fresh(files.LastImported, files.LastFolder);
        CallsPage.ShowAdded(text);
    }

    /// <summary>A calm word above the page: not a failure.</summary>
    private void Say(string? text)
    {
        HintText.Text = text ?? "";
        Hint.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        Announce.Changed(HintText, HintText.Text, ref hintTold);
        hintTimer.Stop();
        if (text != null) hintTimer.Start();
    }

    private string RecoveredTitle(RecoveredCall recovered) =>
        recovered.Title is { Length: > 0 } title ? title
        : client.Calls?.FirstOrDefault(call => call.Id == recovered.Id) is { } saved ? Shelf.Title(saved) : Speech.Text("common.call");

    // #103 transitions 57, 58: plain line and buttons, no animation.
    private void OpenRecovered(object sender, RoutedEventArgs e)
    {
        if (client.Recovered.FirstOrDefault() is { } recovered) CallsPage.OpenFromRow(recovered.Id); // Transition 58: as a click on its row.
    }

    private void DismissRecovered(object sender, RoutedEventArgs e) => Run(client.DismissRecoveredAsync);

    // Transitions 94-96: a plain line and buttons, no animation. A press that began on one question never answers the next one.
    private void DrawCare(bool calls)
    {
        care = calls && !client.Detached ? Care.Next(client) : null;
        Show(CareNote, care != null);
        if (care != null)
        {
            CareText.Text = care.Text;
            CareText.ToolTip = care.Details;
            CareYes.Content = care.Yes;
            Show(CareYes, care.Yes != null);
            CareNo.Content = care.No;
            CareNo.ToolTip = care.NoTip;
        }
        Announce.Changed(CareText, care?.Text ?? "", ref careTold);
    }

    private void PressCare(object sender, MouseButtonEventArgs e) => carePressed = care;

    private void PressCareKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Space or Key.Enter)) return;
        if (e.IsRepeat) e.Handled = true;
        else carePressed = care;
    }

    private bool CareChanged()
    {
        var pressed = carePressed ?? care;
        carePressed = null;
        return pressed != care;
    }

    private void AnswerCareYes(object sender, RoutedEventArgs e)
    {
        if (CareChanged()) return;
        if (care?.Kind == CareKind.Sound) AnswerSound(keep: true);
        if (care?.Kind != CareKind.Settings) return;
        var dialog = new OpenFolderDialog { Title = Speech.Text("settings.recordings-folder") };
        if (dialog.ShowDialog(this) == true) Run(async () => { await client.SetRecordingsAsync(dialog.FolderName); await client.ListCallsAsync(); });
    }

    private void AnswerCareNo(object sender, RoutedEventArgs e)
    {
        if (CareChanged()) return;
        switch (care?.Kind)
        {
            case CareKind.Settings: Run(client.AcceptSettingsAsync); break;
            case CareKind.Projects: Run(client.ResetProjectsAsync); break;
            case CareKind.Sound: AnswerSound(keep: false); break;
        }
    }

    private void AnswerSound(bool keep)
    {
        if (care?.Question is { } question) Run(() => client.ChooseSoundAsync(question, keep));
    }

    private string RecordTitle() => client.Title is { Length: > 0 } title ? title
        : client.File != null ? System.IO.Path.GetFileNameWithoutExtension(client.File.Source?.Name) is { Length: > 0 } name ? name : Speech.Text("common.recording-from-a-file")
        : client.Started is { } started ? Speech.Text("minutes.call") + CallsText.Lower(CallsText.Title(started, DateTime.Now)) : Speech.Text("common.call");

    private string RecordKind() => client.Marked ? Speech.Text("common.call") : client.Kind switch
    {
        Kinds.Project => Speech.Text("common.project"),
        Kinds.Video => Speech.Text("common.video"),
        Kinds.Audio => Speech.Text("common.audio"),
        _ => client.File != null ? Speech.Text("common.recording") : Speech.Text("common.call"),
    };

    /// <summary>The text of this file is not final yet.</summary>
    private bool Partial => !client.Project && client.Past && (client.ReadOnly || client.File is { State: not "done" });

    /// <summary>The file has become ready while its progress was shown: the ring gathers, then flies into the player.</summary>
    private void Finished()
    {
        finishTimer.Stop();
        if (finishing == null) return;
        var ring = Intake.Ring(Flight);
        if (finishing == client.Id && ring is { } from)
            flying = (finishing, from.Center, from.Radius, new RaySignState { Speakers = Shelf.Speakers(client.Parts) });
        finishing = intakeShown = null;
        Intake.Reset();
        Draw();
    }

    private Rect? Track() => Player.IsVisible && Player.Seek.ActualWidth > 0
        ? new Rect(Player.Seek.TranslatePoint(new Point(), Flight), Player.Seek.RenderSize) : null;

    private (double X, Color Fill)? KnobAt() => Player.KnobAt(Flight);

    private RayGrass? Grass() => Track() == null ? null : Player.Garden.Grass(Flight);

    /// <summary>The unroll stopped at one moment, null to let it go: only for pictures of the demo.</summary>
    internal void HoldUnroll(double? at)
    {
        Flight.Stop();
        Flight.Held = at;
        if (at != null) Flight.Start(new Point(Flight.ActualWidth / 2, 120), GrassUnroll.RowRadius(60), Shelf.Speakers(client.Parts), Grass, knob: KnobAt);
    }

    private void Fly()
    {
        if (flying is not { } f || f.Call != client.Id || calls) return;
        var intake = Intake.IsVisible;
        flying = null;
        unrolledFrom = intake ? null : (f.Call, f.Center, f.Radius);
        Dispatcher.BeginInvoke(() =>
        {
            if (intake) Intake.FlyFrom(f.Center, f.Radius, Flight);
            else if (Player.IsVisible)
                Flight.Start(f.Center, f.Radius, client.Parts != null ? Shelf.Speakers(client.Parts) : f.State.Speakers ?? Shelf.Speakers(null),
                    Grass, knob: KnobAt, waiting: UnrollReady ? null : WaitingLanding);
        }, DispatcherPriority.Loaded);
    }

    // The name of the recording

    private void StartRename(object sender, RoutedEventArgs e) => StartRename();

    private void StartRename()
    {
        if (!TitleButton.IsVisible) return;
        TitleEdit.Text = RecordTitle();
        TitleEdit.Visibility = Visibility.Visible;
        TitleButton.Visibility = Visibility.Collapsed;
        TitleEdit.Focus();
        TitleEdit.SelectAll();
    }

    private void TitleKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) EndRename(save: true);
        else if (e.Key == Key.Escape) EndRename(save: false);
        else return;
        e.Handled = true;
    }

    private void TitleLost(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (TitleEdit.IsVisible) EndRename(save: false);
    }

    private void EndRename(bool save)
    {
        var (name, id) = (TitleEdit.Text.Trim(), client.Id);
        TitleEdit.Visibility = Visibility.Collapsed;
        Draw();
        TitleButton.Focus();
        if (save && id != null && name != "" && name != RecordTitle()) Run(() => client.Project ? client.RenameProjectAsync(id, name) : client.RenameCallAsync(id, name));
    }

    private void Mark(object sender, RoutedEventArgs e)
    {
        if (client.Id is { } id) Run(() => client.MarkCallAsync(id, !client.Marked));
    }

    private void ShowProgress(object sender, RoutedEventArgs e) => ShowProgressPage();

    internal void ShowProgressPage()
    {
        reading = null;
        focusHeading = true;
        Draw();
    }

    internal void RefreshArchive() =>
        CallsPage.Refresh(calls && IsVisible && WindowState != WindowState.Minimized, starting());

    private void OnStageWork(object? sender, WorkUpdate update)
    {
        if (update.Work.Call == client.Id) Dispatcher.BeginInvoke(() => app.Guard(Draw));
    }

    private void Draw()
    {
        if (client.Project) listening.Follow();
        var sameRecord = shown == client.Id;
        if (!sameRecord)
        {
            CloseProtocolWindow();
            Strip.CloseMenu(); // The consent in it was for the recording before.
            shown = client.Id;
            listening.Follow();
            MinutesList.Reset();
            Feed.Reset(fromStart: client.Past);
            HideSearch();
            protocolPane = false;
            if (client.Id == null) calls = true;
            else if (client.Busy) calls = PrepareCall != null;
            reading = client.Detached ? client.Id : null;
            finishing = null;
            Intake.Reset();
            if (TitleEdit.IsVisible) TitleEdit.Visibility = Visibility.Collapsed;
        }
        var partial = !calls && Partial;
        var loadingFile = client.File is { State: "running", Stage: "loading" };
        var processingFile = client.File != null && !loadingFile && WorkStageText.Active(client);
        if (processingFile) reading = client.Id;
        if (loadingFile && !client.Detached) reading = null;
        if (!calls && intakeShown == client.Id && client.Id != null && !partial && finishing == null && reading != client.Id)
        {
            // It has just become ready under the eyes of the user.
            finishing = client.Id;
            Intake.Finish(Shelf.Speakers(client.Parts));
            if (RayMotion.Current.Allows(RayRole.Morph)) finishTimer.Start();
            else Dispatcher.BeginInvoke(Finished);
        }
        var intake = !calls && (partial && reading != client.Id || finishing != null && finishing == client.Id);
        if (!ProtocolWindowPlan.KeepOpen(sameRecord, !calls && !intake, client.Past)) CloseProtocolWindow();
        if (protocolWindow != null) protocolWindow.Title = ProtocolWindowTitle();
        if ((calls || intake) && SearchBar.Visibility == Visibility.Visible) HideSearch();
        intakeShown = intake ? client.Id : null;
        var present = client.Phase != Phase.Idle;
        Show(LibrarySign, !client.Detached && (calls || client.Recordings == null)); // In a record the back arrow stands there.
        Show(DetachedSign, client.Detached && !listening.Choice.Playable);
        if (client.Detached) DetachedSign.State = new() { Speakers = Shelf.Speakers(client.Parts) };
        if (!client.Detached && LiveCallUi.IsLive(client.Phase) && client.Id is { } live) liveCall = live;
        Show(RecordDot, client.Phase is Phase.Loading or Phase.Live && !client.CoreLost);
        DrawLive();
        if (savedCall != null && client.Id == savedCall) HideSavedNotice();
        var named = !calls && client.Past && client.Id != null;
        // A saved call is a record like any other: its own title, not a generic word.
        var heading = calls ? Speech.Text("minutes.recordings") : client.Busy || client.Id == null ? Speech.Text("common.minutes")
            : client.Title is { Length: > 0 } || client.File != null ? RecordTitle() : Speech.Text("common.call");
        TitleText.Text = heading;
        Title = Speech.Text("minutes.busy-daisy", heading);
        Show(NewCallButton, calls && PrepareCall != null && !LiveCallUi.ShowsButton(client.Phase, calls));
        NewCallText.Text = client.Busy ? Speech.Text("minutes.show-the-call") : Speech.Text("common.start-a-transcript");
        NewCallIcon.Icon = client.Busy ? "show-call" : "record";
        System.Windows.Automation.AutomationProperties.SetName(NewCallButton, NewCallText.Text);
        Show(OpenFileButton, calls && PrepareCall != null);
        Show(SettingsButton, calls && SettingsOpening != null);
        Show(CallsPage.OpenButton, PrepareCall == null);
        Show(TitleText, !named);
        var title = RecordTitle();
        TitleButtonText.Text = title;
        AutomationProperties.SetName(TitleButton, Speech.Text("minutes.rename", title));
        Show(TitleButton, named && !TitleEdit.IsVisible);
        if (!named && TitleEdit.IsVisible) TitleEdit.Visibility = Visibility.Collapsed;
        // A file still being recognised knows its whole length from the start.
        var length = Shelf.Length((int)(Partial && client.File?.DurationS is { } whole ? whole : client.Elapsed.TotalSeconds));
        WhenText.Text = client.Busy ? CallTime.Format(client.Elapsed.TotalSeconds)
            : named ? RecordKind() + (length == "" ? "" : ", " + length)
            : (client.Started is { } started ? CallsText.Title(started, DateTime.Now) + ", " : "") + CallsText.Length((int)client.Elapsed.TotalSeconds);
        Show(WhenText, !calls);
        MarkButton.Content = client.Marked ? Speech.Text("minutes.not-a-call") : Speech.Text("minutes.this-is-a-call");
        MarkButton.ToolTip = client.Marked ? Speech.Text("minutes.remove-from-calls") : Speech.Text("minutes.show-among-calls");
        Show(MarkButton, named && client.File != null && client.Kind != Kinds.Call);
        CallsButton.Content = calls ? client.Project ? Speech.Text("minutes.back-to-the-project") : client.File == null && client.Busy ? Speech.Text("minutes.back-to-the-call") : Speech.Text("minutes.back-to-the-recording") : Speech.Text("common.all-recordings");
        // In the main window a record goes back by the arrow on the left; a separate window keeps «Все записи», it opens another window.
        var back = !calls && !client.Detached && client.Recordings != null;
        Show(BackButton, back);
        Show(CallsButton, !back && (client.Detached || (calls ? present && !(PrepareCall != null && client.Busy) : client.Recordings != null)));
        TalkButton.Content = talk ? Speech.Text("minutes.hide-the-conversation") : Speech.Text("minutes.show-the-conversation");
        Show(TalkButton, !calls && !intake && !client.Project);
        Show(CopyButton, !calls && !intake && client.MinuteItems.Count > 0);
        Show(MoreButton, !calls && !intake && RecordDelete.Offered(client.Past, client.Id, client.Project, client.Busy, client.File?.Active == true));
        CopyButton.Style = (Style)FindResource(client.Phase == Phase.Done ? "Primary" : typeof(Button));
        Show(CallPage, !calls && !intake);
        Show(CallsPage, calls);
        Show(Intake, intake);
        if (intake) Intake.Draw();
        Show(ReadOnlyNote, !calls && !intake && partial && !processingFile);
        Announce.Changed(ReadOnlyText, ReadOnlyNote.Visibility == Visibility.Visible ? ReadOnlyText.Text : "", ref readOnlyTold);
        DrawCare(calls);
        var recovered = calls ? client.Recovered.FirstOrDefault() : null;
        Show(RecoveredNote, recovered != null);
        if (recovered != null)
            RecoveredText.Text = Speech.Text("minutes.the-call-was-restored-after") + RecoveredTitle(recovered);
        Announce.Changed(RecoveredText, recovered != null ? RecoveredText.Text : "", ref recoveredTold);
        Show(Strip, !client.Detached && !calls && !intake && present && !client.Project);
        // While a call is recorded the player is not there at all: nothing may sound then.
        Show(Player, !calls && !intake && client.Phase == Phase.Done);
        Player.Draw();
        Show(ProjectButton, !client.Detached && !calls && OwnerProject != null);
        ProjectButton.Content = client.Project ? Speech.Text("minutes.whole-project") : Speech.Text("minutes.recording-of-the-project");
        DrawReadingLayout();
        Show(UndoButton, client.CanUndo && !partial);
        Show(FolderButton, client.Phase == Phase.Done && client.Folder != null);
        Show(CopyTalkButton, client.Feed.Count > 0);
        Feed.Draw();
        MinutesList.Draw();
        Strip.Draw();
        FileStrip.Draw(!calls && !intake);
        if (calls) CallsPage.Draw();
        var problem = failure != "" ? failure
            : client.CoreLost && !ending ? Speech.Text("common.processing-has-stopped-restart")
            : string.Join("\n", client.Past ? client.Notices.Select(notice => notice.Message) : []);
        ProblemText.Text = problem;
        Show(Problems, problem != "");
        RefreshArchive();
        Fly();
        if (focusHeading && !calls && IsVisible)
        {
            focusHeading = false;
            Dispatcher.BeginInvoke(() =>
            {
                if (TitleButton.IsVisible) TitleButton.Focus();
            }, DispatcherPriority.Input);
        }
    }

    private void DrawSize()
    {
        var large = WindowState == WindowState.Maximized;
        // Windows puts the edge of a maximized window outside the screen.
        Frame.Margin = large ? Native.HiddenEdge(this) : default;
        SizeIcon.Data = Geometry.Parse(large ? "M0,3 H7 V10 H0 Z M3,3 V0 H10 V7 H7" : "M0,0 H10 V10 H0 Z");
        SizeButton.ToolTip = large ? Speech.Text("minutes.restore-the-size") : Speech.Text("minutes.maximize");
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

    private void ShowReply(FeedRow row)
    {
        ShowConversation();
        Feed.ShowRow(row);
    }

    private void ShowConversation()
    {
        protocolPane = false;
        if (!talk) SetTalk(true);
        DrawReadingLayout();
    }

    private void ShowWords(MinuteItem item)
    {
        ShowConversation();
        Feed.ShowWords(item);
        if (listening.Choice.Playable && client.FindRow(item.Utterance, item.Offset) is { } row) listening.Go(row.Part.Start);
    }

    private void SwitchPage(object sender, RoutedEventArgs e) => Run(async () =>
    {
        if (BackToLibrary != null) { BackToLibrary(); return; }
        await ToList();
    });

    private bool goingBack;

    private async Task ToList()
    {
        // A second press while the record rolls back would bring it in again.
        if (goingBack) return;
        goingBack = true;
        try { await ToListOnce(); }
        finally { goingBack = false; }
    }

    private async Task ToListOnce()
    {
        var back = client.Id;
        if (calls && back != null && separate?.Raise(back) == true) return;
        if (!calls && unrolledFrom is { } from && from.Call == back && Player.IsVisible && Track() != null
            && RayMotion.Current.Allows(RayRole.Morph) && !Flight.Flying)
        {
            // Transition 19: back the same way it came, into its row.
            Flight.Start(from.Center, from.Radius, Shelf.Speakers(client.Parts), Grass, reverse: true, KnobAt, waiting: UnrollReady ? null : WaitingLanding);
            await Flight.Completion;
            Player.Opacity = 1;
        }
        unrolledFrom = null;
        ShowPage(!calls);
        if (calls) RecordsShown?.Invoke();
        if (calls && back != null) _ = Dispatcher.BeginInvoke(() => CallsPage.FocusRow(back), DispatcherPriority.Input);
        else if (!calls) focusHeading = true;
    }

    private void MoreMenu(object sender, RoutedEventArgs e)
    {
        var menu = ContextMenus.ForButton(MoreButton);
        if (client.Id is { } id && !client.Busy)
        {
            // The core walks the voices of the ready recording; pieces come to the garden of the player.
            var speakers = new MenuItem { Header = Speech.Text("common.work-out-who-speaks") };
            speakers.Click += (_, _) => Run(() => client.FindSpeakersAsync(id));
            menu.Items.Add(speakers);
            if (RecordMinutes.Offered(client))
            {
                var minutes = new MenuItem { Header = RecordMinutes.Name, IsEnabled = RecordMinutes.Allowed(client) };
                if (client.Detached)
                {
                    minutes.ToolTip = RecordMinutes.OnlyMain;
                    ToolTipService.SetShowOnDisabled(minutes, true);
                }
                minutes.Click += (_, _) => ComposeMinutes(id);
                menu.Items.Add(minutes);
            }
        }
        var remove = new MenuItem { Header = Speech.Text("minutes.delete-the-recording") };
        remove.Click += (_, _) => Run(DeleteRecord);
        menu.Items.Add(remove);
        menu.IsOpen = true;
    }

    /// <summary>Transition 80: the menu of the strip below, the same as during a call.</summary>
    private async void ComposeMinutes(string id)
    {
        // The menu that was pressed closes first, and a record opened from its row lands.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Flight.Completion;
        if (calls || client.Id != id || !Strip.IsVisible) return;
        Strip.Compose(RecordMinutes.NeedsSpeakers(client) ? () => client.FindSpeakersAsync(id) : null);
    }

    /// <summary>Transitions 74 and 25: the record goes back into its row, then the row plays the usual deletion with «Отменить».</summary>
    private async Task DeleteRecord()
    {
        if (DeleteDetached != null) { await DeleteDetached(); return; }
        if (calls || client.Id is not { } id) return;
        listening.Stop();
        await ToList();
        if (calls) await CallsPage.DeleteById(id);
    }

    /// <summary>The library deletes the row of a record that was open in its own window.</summary>
    internal Task DeleteRow(string id)
    {
        ShowPage(true);
        return CallsPage.DeleteById(id);
    }

    private void SwitchTalk(object sender, RoutedEventArgs e) => SetTalk(!talk);

    private void SetTalk(bool value)
    {
        talk = value;
        Feed.CloseMenu();
        Draw();
        if (!client.Detached) SavePlace();
    }

    private void Undo(object sender, RoutedEventArgs e) => Run(client.UndoAsync);

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (ProjectSheet.Visibility == Visibility.Visible) return;
        if (SearchShortcut(e)) { e.Handled = true; return; }
        if (SearchBox.IsKeyboardFocusWithin) return;
        if (client.Detached && e.Key == Key.Escape && !TitleEdit.IsKeyboardFocusWithin && !MinutesList.Editing && !Feed.MenuOpen) { Close(); e.Handled = true; return; }
        if (e.Key == Key.F2 && !calls && TitleButton.IsVisible && Keyboard.Modifiers == ModifierKeys.None && !TitleEdit.IsKeyboardFocusWithin)
        {
            StartRename();
            e.Handled = true;
            return;
        }
        if (Strip.MenuOpen || MinutesList.Editing || Feed.MenuOpen || CopyChoices.IsOpen || calls || client.Phase == Phase.Idle) return;
        if (Listen(e)) e.Handled = true;
        else Feed.Shortcut(e);
    }

    /// <summary>Space plays and pauses, arrows move by 5 seconds. Editing keeps its keys.</summary>
    private bool Listen(KeyEventArgs e)
    {
        var focused = Keyboard.FocusedElement;
        if (!PlayerPlan.AcceptKeys(Keyboard.Modifiers != ModifierKeys.None,
            focused is TextBoxBase or ComboBox or ComboBoxItem or CheckBox or GardenStrip, CallPage.IsVisible, Player.IsVisible && listening.Choice.Playable)) return false;
        switch (e.Key)
        {
            case Key.Space:
                Player.TogglePlayback();
                return true;
            case Key.Left or Key.Right:
                listening.Nudge(e.Key == Key.Left ? -1 : 1);
                return true;
            default:
                return false;
        }
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(client.Folder))
            Process.Start(new ProcessStartInfo(client.Folder) { UseShellExecute = true })?.Dispose();
        else Fail(Speech.Text("common.the-folder-of-the-recording"));
    }

    private void CopyMinutes(object sender, RoutedEventArgs e) => Copy(MinutesText.Copy(client.MinuteItems, MinutesList.ByFlow), (Button)sender, Speech.Text("common.copy-the-minutes"));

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
        MinutesText.ForAi(client.File == null ? client.Started : null, client.Elapsed.TotalSeconds, client.Speakers, client.MinuteItems, client.Feed, MinutesList.ByFlow));

    private void CopyFromMenu(string text)
    {
        CopyChoices.IsOpen = false;
        Copy(text, CopyTalkButton, Speech.Text("common.copy"));
    }

    internal static async void Copy(string text, Button button, string name)
    {
        try
        {
            Clipboard.SetText(text);
            button.SetCurrentValue(ContentProperty, Speech.Text("minutes.copied")); // The text from XAML goes on following the language.
        }
        catch (ExternalException) { button.SetCurrentValue(ContentProperty, Speech.Text("common.failed")); }
        await Task.Delay(1500);
        button.SetCurrentValue(ContentProperty, name);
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
        if (CloseDetached != null) { _ = CloseDetached(); return; }
        if (leaving) return;
        listening.Stop();
        MinutesList.CloseEditor();
        Feed.CloseMenu();
        Strip.CloseMenu();
        CopyChoices.IsOpen = false;
        SavePlace();
        // The program stays near the clock; it exits only from the tray menu.
        Leave(Hide);
    }

    // #93 transition 38: the window flies to the tray before hiding.
    private void Leave(Action done)
    {
        if (leaving) return;
        CloseProtocolWindow();
        separate?.CloseProtocols();
        leaving = true;
        Dispatcher.BeginInvoke(() => app.Guard(() => _ = LeaveToTray(done)));
    }

    /// <summary>Demo: the mouse comes to the flower of the header or goes away.</summary>
    internal void SignHoverDemo(bool on) => LibrarySign.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = on ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });

    private async Task LeaveToTray(Action done)
    {
        try { await DesktopFlight.Depart(this, LibrarySign, TrayTarget?.Invoke()); }
        finally
        {
            try { done(); }
            finally { if (!ending) leaving = false; }
        }
    }
}
