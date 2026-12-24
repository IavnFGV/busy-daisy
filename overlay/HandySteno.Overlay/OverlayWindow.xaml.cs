using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using BusyGarden.Support;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Draws <see cref="CallClient"/> and turns clicks into its commands. Call data is never kept here.</summary>
public partial class OverlayWindow : Window
{
    private sealed record Keeper(MinutesModel? Model)
    {
        public override string ToString() => Model?.Name ?? Speech.Of("Не вести", "No minutes");
    }

    private const double BarWidth = 652, BarHeight = 86; // With 16 on each side for the shadow.
    private readonly CallClient client;
    private readonly ICoreChannel channel;
    private readonly DispatcherTimer failureTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly App app = (App)Application.Current;
    private readonly CallSupport support;
    private readonly Preparation? preparation;
    private readonly SettingsWindow settings;
    private readonly UpdateSchedule looking;
    private Task listening = Task.CompletedTask;
    private Size panel;
    private Point panelPosition;
    private System.Drawing.Point? panelPixels;
    private (bool Mic, bool System)? recordingTracks;
    private long heardMic = Stopwatch.GetTimestamp(), heardSystem = Stopwatch.GetTimestamp();
    private readonly DispatcherTimer faultTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool bar, setup, starting, closing, closed, ended, fault;
    private (double Width, double Height)? barSize;
    private bool firstRun;
    private TrayIcon? tray;
    private TrayMenu? trayMenu;
    private TrayState? trayShown;
    private (TrayState State, bool Newer)? menuShown;
    private string failure = "";
    private IReadOnlyList<MinutesModel>? offered;
    private readonly Listening sound;
    private readonly FileDesk files;
    private MinutesWindow? minutes;
    private MeetingMinutesWindow? meeting;
    private bool meetingDismissed, meetingHidden;
    private Rect? meetingOrigin; // the button the minutes window grows out of, once
    private string? meetingCall;
    private bool hadCall, exitRequested, exitConfirmed, loaded;
    private bool savingShown, finalizingCall;
    private Task gathering = Task.CompletedTask;
    private ShownWindows hiddenWindows;
    private string? statusTold, loadingTold;

    /// <param name="preparation">Null for an invented call, which needs no models.</param>
    public OverlayWindow(CallClient client, ICoreChannel channel, CallSupport support, Preparation? preparation, UpdateInstall update, bool showRecords = true)
    {
        (this.client, this.channel, this.support, this.preparation) = (client, channel, support, preparation);
        InitializeComponent();
        // First of all and apart from the window: a failed drawing must not hide that a recording goes on.
        client.PropertyChanged += (_, _) => DrawTray();
        settings = new SettingsWindow(client, preparation, support);
        settings.ConnectUpdate(update, () => UpdateWork.Busy(closing, starting, preparation is { Busy: true },
                client.RequestsWaiting, client.Phase, client.FileJob is { Active: true }, client.Minutes?.State),
            () =>
            {
                if (closing || starting || preparation is { Busy: true } || !client.TryBeginUpdate()) return false;
                if (preparation != null) preparation.Installing = true;
                Draw();
                return true;
            }, () =>
            {
                client.CancelUpdate();
                if (preparation != null) preparation.Installing = false;
                Draw();
            }, RestartAfterUpdate);
        client.UpdateWorkChanged += () => app.Guard(settings.UpdateWorkChanged);
        client.PropertyChanged += (_, _) => app.Guard(settings.UpdateWorkChanged);
        settings.UpdateChanged += Draw;
        if (preparation != null)
        {
            PreparationScreen.Use(preparation);
            preparation.Changed += Draw;
            preparation.Changed += settings.UpdateWorkChanged;
            preparation.Changed += () => app.Guard(ModelsArrived);
        }
        support.Watch(client);
        sound = new Listening(client, () => starting);
        Feed.Use(client, Run, sound);
        sound.Failed += Fail;
        MinutesStrip.Use(client, Run);
        MicStrip.Use(client, Run, BarMicMark);
        MicStrip.Changed += () => app.Guard(Draw);
        MicStrip.Report += (button, text) => OpenSettings(button, SettingsSection.Feedback, text);
        settings.MicCheckStarted += () =>
        {
            ShowFromTray();
            if (bar) SetBar(false);
        };
        MinutesStrip.Connect += button => OpenSettings(button, SettingsSection.Minutes);
        MinutesStrip.Opening += () =>
        {
            meetingOrigin = MinutesStrip.ButtonBounds();
            meetingDismissed = false;
            DrawMeeting();
        };
        LocationChanged += (_, _) => PlaceMeeting();
        SizeChanged += (_, _) => PlaceMeeting();
        files = new FileDesk(client, () => preparation is { Ready: false } ? Speech.Of("Сначала скачайте модели. Без них файл не расшифровать.", "Download the models first. A file cannot be transcribed without them.") : null);
        files.Changed += Draw;
        FileStrip.Use(client, files, Run, reads: false);
        FileStrip.Opening += call => Run(async () =>
        {
            if (minutes?.RaiseDetached(call) == true) return;
            sound.Stop();
            await client.OpenCallAsync(call);
            OpenMinutes(calls: false);
        });
        FilePicker.AcceptDrops(Card, Import, Fail);
        var preferences = app.Options;
        (Width, Height) = (preferences.Width ?? Width, preferences.Height ?? Height);
        PlaceInCorner();
        if (preferences is { Left: { } left, Top: { } top }) (Left, Top) = (left, top);
        looking = new UpdateSchedule(support.Updates, () => app.Options.CheckUpdates);
        looking.Checked += () => app.Guard(settings.UpdateLooked);
        Closed += (_, _) => looking.Dispose();
        client.PropertyChanged += (_, _) => app.Guard(Draw);
        client.Metered += (mic, system) => app.Guard(() => Meter(mic, system));
        failureTimer.Tick += (_, _) => Fail("");
        faultTimer.Tick += (_, _) => ForgetFault();
        app.Privacy.Changed += Draw;
        app.ThemeChanged += Draw;
        app.ThemeChanged += DesktopFlight.ClearPrepared;
        RayMotion.Current.Changed += () =>
        {
            if (!RayMotion.Current.Allows(RayRole.Morph))
            {
                DesktopFlight.ClearPrepared();
                meeting?.FinishMotion();
                FinishBarMotion();
                if (client.Phase == Phase.Saving) Draw();
                MicRing.RenderTransform = System.Windows.Media.Transform.Identity;
                SystemRing.RenderTransform = System.Windows.Media.Transform.Identity;
                Loading.BeginAnimation(OpacityProperty, null);
                if (client.Phase != Phase.Loading && client.Phase != Phase.Saving) Show(Loading, false);
            }
        };
        StateChanged += (_, _) => Draw();
        IsVisibleChanged += (_, _) => DrawTray();
        PreviewKeyDown += Shortcut;
        Loaded += async (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            if (!Native.OnScreen(Card.PointToScreen(new Point(Card.ActualWidth / 2, 26)))) PlaceInCorner();
            if (Native.OnHotkey(this, preferences.Hotkey, ToggleHidden))
                HideButton.ToolTip = Speech.Of($"Спрятать или вернуть: {preferences.Hotkey}", $"Hide or show: {preferences.Hotkey}");
            else
                Fail(Speech.Of($"Сочетание {preferences.Hotkey} занято другой программой, спрятать окно им не получится.", $"{preferences.Hotkey} is taken by another program, so it cannot hide the window."));
            // A build made by hand asks only when the update screen is opened.
            if (support.App.Version.Released) looking.Start();
            // Nothing is shown until it is known whether the models are there (#121).
            Opacity = 0;
            listening = Listen();
            if (preparation != null) await preparation.LoadAsync();
            if (preparation is { Ready: false })
            {
                // Transition 1: the first launch shows the download, not an empty list.
                firstRun = true;
                Opacity = 1;
                WindowAppear.Play(this);
            }
            else
            {
                Hide();
                Opacity = 1;
                if (showRecords) { OpenMinutes(calls: true); WindowAppear.Play(Minutes()); }
            }
            await listening;
        };
        trayShown = DescribeTray();
        tray = new TrayIcon(DrawTrayIcon(trayShown.Recording), trayShown.Tip);
        tray.MenuAsked += () => app.Guard(ShowTrayMenu);
        tray.OpenAsked += () => app.Guard(OpenFromTray);
        Draw();
    }

    private async Task Listen()
    {
        try { await client.RunAsync(); }
        catch (IOException) { } // Shown as a lost core.
        catch (Exception error) when (!FaultGuard.Fatal(error))
        {
            app.Report(error);
            // The core still records. With nobody reading its messages it would stop before the call is saved.
            try { await foreach (var _ in channel.ReadAsync()) { } }
            catch (IOException) { }
        }
        ended = true;
        app.Guard(Draw);
        await support.CoreEndedAsync(channel);
    }

    // Drawing

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A saved call is shown in the window of its own. This one is for the call that goes on or has just ended.</summary>
    private bool Idle => setup || client.Past || client.Phase == Phase.Idle;

    /// <summary>Sound is being written, also when the window has lost touch with a core that is still alive.</summary>
    private bool Recording => client.Phase is Phase.Loading or Phase.Live && !(client.CoreLost && ended);

    private void DrawTray() => app.Guard(() =>
    {
        if (tray == null) return;
        var now = DescribeTray();
        if (now != trayShown) tray.Update(now.Tip, now.Recording != trayShown?.Recording ? DrawTrayIcon(now.Recording) : null);
        trayShown = now;
        if (trayMenu is { IsVisible: true }) DrawTrayMenu();
    });

    private void Draw()
    {
        DrawUpdateDots();
        DesktopFlight.ClearPrepared();
        DrawTray();
        sound.Follow();
        if (client.Busy && !client.Past) hadCall = true;
        if (finalizingCall) return;
        if (hadCall && client.Phase == Phase.Done && !client.Past)
        {
            hadCall = false;
            if (!closing)
            {
                finalizingCall = true;
                Dispatcher.BeginInvoke(new Action(CallSaved));
                return;
            }
        }
        var phase = Idle ? Phase.Idle : client.Phase;
        if (phase == Phase.Saving && bar) { SetBar(false); return; }
        if (phase == Phase.Saving && barSize != null && RayMotion.Current.Allows(RayRole.Morph)) return;
        var enteringSaving = phase == Phase.Saving && !savingShown;
        var rings = enteringSaving && RayMotion.Current.Allows(RayRole.Morph) && IsVisible
            ? CaptureSoundRings() : [];
        savingShown = phase == Phase.Saving;
        var idle = phase == Phase.Idle;
        var panelVisible = !bar && WindowState != WindowState.Minimized;
        Show(RecordDot, !idle);
        RecordDot.SetResourceReference(Shape.FillProperty, Recording ? "Record" : "Muted");
        ClockText.Text = idle ? Speech.Of("Звонок", "Call") : CallTime.Format(client.Elapsed.TotalSeconds);
        Show(StopButton, client.Busy);
        StopButton.IsEnabled = phase != Phase.Saving && !client.CoreLost;
        StopButton.Content = phase switch
        {
            Phase.Saving => Speech.Of("Сохраняем…", "Saving…"),
            Phase.SaveFailed => Speech.Of("Повторить", "Try again"),
            _ => Speech.Of("Остановить", "Stop"),
        };
        Show(AgainButton, phase == Phase.Done && !client.CoreLost);

        var problems = ProblemList().ToList();
        var reportable = fault || client.CoreLost || client.Notices.Any(notice => notice.Level == "error");
        var warning = failure != "" || reportable;
        Problems.SetResourceReference(Border.BackgroundProperty, warning ? "WarningTint" : "Tint");
        ProblemText.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Ink");
        ProblemText.Text = string.Join("\n", problems);
        Show(Problems, problems.Count > 0 && !bar);
        Show(TellButton, reportable);
        Show(UnmuteButton, client.Microphone is { LeftOff: true } && !client.CoreLost);
        Show(WriteButton, !bar);
        Show(FoldButton, !idle && phase != Phase.Saving);
        var micWarning = MicStrip.Draw(Recording, panelVisible, bar && WindowState != WindowState.Minimized, problems.Count > 0);
        var prepared = preparation is not { Ready: false };
        Show(Setup, idle && prepared && panelVisible);
        Show(PreparationScreen, idle && !prepared && panelVisible);
        Show(Conversation, !idle && panelVisible);
        Show(Foot, !bar);
        DrawDevices(MicBox, client.Microphones);
        DrawDevices(SystemBox, client.Outputs);
        AllowStart();

        DrawActivity(phase);
        DrawStages();
        OfferMinutes();
        MinutesStrip.Draw();
        DrawMeeting();
        if (phase == Phase.Saving)
        {
            ShowSavingRing(rings);
        }
        else
        {
            Feed.Visibility = Visibility.Visible;
            Loading.StagesShown = true;
            DrawLoading(phase == Phase.Loading);
        }
        // The progress percent changes every tick: only the saving phase itself is news.
        Announce.Changed(Loading.Label, phase == Phase.Saving ? "saving" : "", ref loadingTold); // a key, not the text with its percent
        Feed.Draw(Loading.Visibility == Visibility.Visible);
        var newer = support.Updates.State == UpdateState.Available;
        Show(VersionButton, idle);
        Show(AllRecordsButton, !idle || !prepared);
        Show(CallsPanel, client.Recordings != null);
        VersionButton.Content = newer ? Speech.Of("Есть обновление", "Update available") : Speech.Of($"Версия {support.App.Version.Product}", $"Version {support.App.Version.Product}");
        VersionButton.SetResourceReference(ForegroundProperty, newer ? "AccentText" : "Muted");
        Show(UndoButton, !idle && client.CanUndo);
        Show(FolderButton, phase == Phase.Done && client.Folder != null);
        Show(CopyButton, !idle && client.Feed.Count > 0);
        Show(MinutesStrip, !idle && panelVisible);
        FileStrip.Draw(panelVisible);
        var status = Status(phase);
        StatusText.Text = status;
        // The live lag number changes every tick: same news until the phase itself changes.
        Announce.Changed(StatusText, phase == Phase.Live && client.Lag >= 3 ? Speech.Of("Текст отстаёт", "The text is behind") : status, ref statusTold);
        DrawLast(phase, problems, micWarning);
    }

    /// <summary>Before a call: the previous choice, but the consent is asked for again.</summary>
    private void DrawMeeting()
    {
        var active = !closing && client.Busy && !client.Past;
        if (!active || meetingCall != client.Id)
        {
            meeting?.CloseForGood();
            meeting = null;
            meetingDismissed = false;
            meetingHidden = false;
            meetingCall = active ? client.Id : null;
        }
        var available = active && (meeting != null || client.Minutes is { On: true } || client.MinuteItems.Count > 0);
        MinutesStrip.ShowMeetingButton(available && meetingDismissed);
        if (!available || meetingDismissed || meetingHidden) return;
        if (meeting == null)
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            meeting = new MeetingMinutesWindow(client, sound, Run, item =>
            {
                ShowFromTray();
                if (bar) SetBar(false);
                Feed.ShowWords(item);
            }, button => OpenSettings(button, SettingsSection.Minutes), () =>
            {
                meetingDismissed = true;
                MinutesStrip.ShowMeetingButton(true);
                DrawTray();
            }, () => bar || !IsVisible || WindowState != WindowState.Normal ? null : MinutesStrip.ShownButtonBounds());
            PlaceMeeting(force: true);
        }
        if (!meeting.IsVisible)
        {
            PlaceMeeting();
            var origin = meetingOrigin;
            meetingOrigin = null;
            meeting.Open(origin);
            DrawTray();
        }
        meeting.Draw();
    }

    private void PlaceMeeting(bool force = false)
    {
        if (meeting == null || (!force && (bar || !IsVisible || WindowState != WindowState.Normal))) return;
        Native.PlaceSettings(meeting, this, new Size(280, 300), preferLeft: true);
        meeting.FaceCall(meeting.Left < Left);
    }

    private void OfferMinutes()
    {
        Show(MinutesSetup, client.MinutesModels.Count > 0);
        if (ReferenceEquals(offered, client.MinutesModels)) return;
        var before = offered == null ? app.Options.Minutes : (MinutesBox.SelectedItem as Keeper)?.Model?.Id;
        offered = client.MinutesModels;
        var keepers = offered.Where(model => model.Ready).Select(model => new Keeper(model)).Prepend(new Keeper((MinutesModel?)null)).ToList();
        MinutesBox.ItemsSource = keepers;
        MinutesBox.SelectedIndex = Math.Max(0, keepers.FindIndex(keeper => keeper.Model?.Id == before));
        ConsentBox.IsChecked = false; // It was given for what the old list showed.
        DrawConsent();
        Show(ConnectButton, offered.Any(model => !model.Ready));
    }

    private void MinutesChosen(object sender, SelectionChangedEventArgs e)
    {
        ConsentBox.IsChecked = false;
        DrawConsent();
    }

    private void ConsentChanged(object sender, RoutedEventArgs e) => DrawConsent();

    private void DrawConsent()
    {
        var model = (MinutesBox.SelectedItem as Keeper)?.Model;
        Show(ConsentBox, model is { Cloud: true });
        ConsentText.Text = model == null ? "" : MinutesText.Consent(model);
        MinutesNote.Text = model switch
        {
            null => "",
            { Cloud: false } => MinutesText.Stays(model),
            _ when ConsentBox.IsChecked == true => (model.Codex ? Speech.Of("Протокол будет после звонка. ", "The minutes come after the call. ") : "") + Speech.Of("Звук остаётся на компьютере. ", "The sound stays on the computer. ") + MinutesText.Warning(model),
            _ => Speech.Of("Без разрешения запись пойдёт без протокола.", "Without permission the call is recorded without minutes."),
        };
        Show(MinutesNote, MinutesNote.Text != "");
    }

    private MinutesRequest? ChosenMinutes() => (MinutesBox.SelectedItem as Keeper)?.Model switch
    {
        { Cloud: true } cloud => ConsentBox.IsChecked == true ? MinutesRequest.For(cloud) : null,
        { } local => MinutesRequest.For(local),
        null => null,
    };

    private void OpenMinutesSettings(object sender, RoutedEventArgs e) => OpenSettings((Button)sender, SettingsSection.Minutes);

    private void DrawLoading(bool loading)
    {
        if (loading)
        {
            Loading.BeginAnimation(OpacityProperty, null);
            Show(Loading, true);
        }
        else if (client.Feed.Count > 0 || client.MicDraft != "" || client.SystemDraft != "")
        {
            Show(Loading, false); // The text matters more than the ending.
        }
        else if (Loading.Visibility == Visibility.Visible && !Loading.HasAnimatedProperties)
        {
            // The ring closes and gathers into the logo before the conversation takes its place.
            Loading.Complete();
            var motion = RayMotion.Current.Allows(RayRole.Morph);
            var leave = new DoubleAnimation(0, motion ? TimeSpan.FromSeconds(Timings.Get("load-fade").Seconds) : TimeSpan.Zero)
                { BeginTime = motion ? TimeSpan.FromSeconds(Timings.Get("load-hold").Seconds) : TimeSpan.Zero };
            leave.Completed += (_, _) => { if (client.Phase != Phase.Loading) Show(Loading, false); };
            Loading.BeginAnimation(OpacityProperty, leave);
        }
    }

    private void DrawActivity(Phase phase)
    {
        var showSound = client.Busy && phase != Phase.Saving && phase != Phase.SaveFailed && !client.CoreLost && WindowState != WindowState.Minimized;
        Show(Meters, showSound && !bar);
        Show(BarRings, showSound && bar);
        DrawSoundState();
        var size = CallsText.Size(client.WrittenBytes);
        SavedText.Text = client.CoreLost ? Recording ? Speech.Of("Запись идёт, но окно её не видит", "Recording goes on, but the window cannot see it") : Speech.Of($"До остановки записано {size}", $"{size} recorded before the stop") : phase switch
        {
            Phase.Saving => Speech.Of($"Сохраняем звук и текст, {size}", $"Saving the sound and the text, {size}"),
            Phase.SaveFailed => Speech.Of("Не удалось сохранить запись", "Could not save the recording"),
            Phase.Done => Speech.Of($"В папке две дорожки звука и текст, {size}", $"The folder has two sound tracks and the text, {size}"),
            _ => Speech.Of($"Пишем на диск: {size}", $"Writing to disk: {size}"),
        };
        Show(MemoryPanel, client.Memory != null && !client.CoreLost);
        if (client.Memory is not { } memory) return;
        var own = memory.Core + (client.LocalProcessing ? Environment.WorkingSet : 0);
        MemoryText.Text = Speech.Of($"Память {CallsText.Size(own)}", $"Memory {CallsText.Size(own)}");
        MemoryUsed.Width = 72.0 * memory.Used / memory.Total;
        MemoryOwn.Width = Math.Max(4, 72.0 * own / memory.Total);
        var low = memory.Total - memory.Used < 2L << 30;
        MemoryText.SetResourceReference(TextBlock.ForegroundProperty, low ? "Warning" : "Muted");
        MemoryPanel.ToolTip = Speech.Of($"Программа занимает {CallsText.Size(own)}.\nВсего занято {CallsText.Size(memory.Used)} из {CallsText.Size(memory.Total)}.", $"The program uses {CallsText.Size(own)}.\nIn use overall: {CallsText.Size(memory.Used)} of {CallsText.Size(memory.Total)}.") +
                              (low ? Speech.Of("\nПамяти мало, распознавание может замедлиться.", "\nMemory is low, transcribing may slow down.") : "");
    }

    private void Meter(double mic, double system)
    {
        if (recordingTracks is { Mic: false } || MicOff || TrackMissing("mic")) mic = 0;
        if (recordingTracks is { System: false } || TrackMissing("system")) system = 0;
        var now = Stopwatch.GetTimestamp();
        if (SoundState.Audible(mic)) heardMic = now;
        if (SoundState.Audible(system)) heardSystem = now;
        DrawLost();
        MicRing.Push(mic);
        SystemRing.Push(system);
        SetupMicRing.Push(mic);
        SetupSystemRing.Push(system);
        BarMicRing.Push(mic);
        BarSystemRing.Push(system);
        Loading.Ring.Push(Math.Max(mic, system));
        if (Meters.IsVisible || BarRings.IsVisible) DrawSoundState();
    }

    private bool MicOff => client.Microphone?.Muted == true;

    private bool TrackMissing(string track) => client.Notices.Any(notice => notice.Code == $"device_{track}" || notice.Code == $"source_{track}" || notice.Code == $"gap_live_{track}");

    private bool lostSeen;

    private void DrawLost()
    {
        var micLost = client.Busy && TrackMissing("mic");
        var systemLost = client.Busy && TrackMissing("system");
        MicRing.Lost = BarMicRing.Lost = micLost;
        SystemRing.Lost = BarSystemRing.Lost = systemLost;
        var any = micLost || systemLost;
        // Unfold the bar once per new problem, so the text with the reason is seen.
        if (any && !lostSeen && bar && client.Phase != Phase.Saving) SetBar(false);
        lostSeen = any;
    }

    private void DrawMicSwitch()
    {
        MicRing.Muted = BarMicRing.Muted = MicOff;
        var name = MicOff ? Speech.Of("Включить микрофон", "Turn the microphone on") : Speech.Of("Выключить микрофон для всех программ", "Mute the microphone for all programs");
        foreach (var button in new[] { MicButton, BarMicButton })
        {
            button.IsEnabled = client.Microphone is { Present: true } && client.Phase is Phase.Loading or Phase.Live;
            button.ToolTip = name;
            AutomationProperties.SetName(button, name);
        }
    }

    private void SwitchMic(object sender, RoutedEventArgs e) => Run(() => client.MuteAsync(!MicOff));

    private void Unmute(object sender, RoutedEventArgs e) => Run(() => client.MuteAsync(false));

    private void DrawSoundState()
    {
        DrawMicSwitch();
        var quietMic = client.Notices.FirstOrDefault(notice => notice.Code == "quiet_mic");
        var mic = SoundState.Describe(recordingTracks?.Mic, MicOff, quietMic != null, Stopwatch.GetElapsedTime(heardMic),
            client.Microphone?.Doubt);
        var system = SoundState.Describe(recordingTracks?.System, false, false, Stopwatch.GetElapsedTime(heardSystem));
        MicState.Text = TrackMissing("mic") ? Speech.Of("Нет звука", "No sound") : mic;
        SystemState.Text = TrackMissing("system") ? Speech.Of("Нет звука", "No sound") : system;
        MicState.ToolTip = quietMic?.Message;
        if (!bar) return;
        var label = Speech.Of($"Я — {mic}. Собеседники — {system}.", $"Me: {mic}. Others: {system}.");
        BarRings.ToolTip = label;
        AutomationProperties.SetName(BarRings, label);
    }

    private void DrawStages()
    {
        Loading.Draw(client.Stages);
        Loading.Hint = Speech.Of("Говорить уже можно: звук пишется, текст догонит.", "You can talk already: the sound is being recorded, the text will catch up.");
    }

    private IEnumerable<string> ProblemList()
    {
        if (failure != "") yield return failure;
        if (fault)
            yield return Recording ? Speech.Of("В окне произошла ошибка. Запись продолжается.", "The window had an error. Recording goes on.")
                : Speech.Of("В окне произошла ошибка. Если что-то не отвечает, перезапустите программу.", "The window had an error. If something does not respond, restart the program.");
        if (client.CoreLost && !closing)
            yield return Recording ? Speech.Of("Окно потеряло связь с обработкой, но запись идёт. Закройте программу, чтобы сохранить звонок, и откройте снова.", "The window lost touch with processing, but recording goes on. Close the program to save the call, then open it again.")
                : Speech.Of("Обработка остановилась. Перезапустите программу.", "Processing has stopped. Restart the program.");
        if (app.OptionsLost)
            yield return Speech.Of("Не удалось прочитать настройки, взяты обычные. Если окна были спрятаны от демонстрации, сейчас их видно.", "Could not read the settings, the usual ones are used. If the windows were hidden from screen sharing, they are visible now.");
        if (app.Privacy.Refused) yield return Speech.Of("Windows не дала спрятать окна: на демонстрации экрана их увидят.", "Windows did not let the windows hide: they will be seen when you share the screen.");
        if (client.Microphone is { LeftOff: true } && !client.CoreLost)
            yield return Speech.Of("Микрофон выключен для всех программ. Он включится сам, когда вы закроете «Ромашку».", "The microphone is off for all programs. It turns on by itself when you close Busy Daisy.");
        foreach (var notice in client.Notices) yield return notice.Message;
    }

    private string Status(Phase phase)
    {
        var here = client.LocalProcessing;
        if (!client.Connected && !client.CoreLost) return Speech.Of("Запускаемся…", "Starting…");
        return phase switch
        {
            Phase.SaveFailed => Speech.Of("Ошибка сохранения", "Could not save"),
            Phase.Done when client.SpeakersState == "failed" => Speech.Of("Сохранено, собеседники не различены", "Saved, speakers not told apart"),
            Phase.Done => here ? Speech.Of("Сохранено на диске", "Saved on the disk") : Speech.Of("Сохранено на сервере", "Saved on the server"),
            Phase.Saving when client.SpeakersState == "refining" => Speech.Of("Уточняем собеседников…", "Refining the speakers…"),
            Phase.Live when client.SpeakersState == "failed" => Speech.Of("Собеседники не различаются, запись идёт", "Speakers are not told apart, recording goes on"),
            Phase.Live when client.Lag >= 3 => Speech.Of($"Текст отстаёт на {client.Lag:0} с", $"The text is {client.Lag:0} s behind"),
            _ when here && client.Minutes is { On: true, Cloud: true } => Speech.Of("Звук остаётся на компьютере", "Sound stays here"),
            _ => here ? Speech.Of("Всё считается на компьютере", "All on this computer") : Speech.Of("Звук и текст обрабатываются на сервере", "Processed on the server"),
        };
    }

    private void DrawLast(Phase phase, List<string> problems, string? micWarning)
    {
        LastText.Inlines.Clear();
        if (!bar) return;
        if (micWarning != null) LastText.Text = micWarning;
        else if (problems.Count > 0) LastText.Text = problems[0];
        else if (phase == Phase.Idle) LastText.Text = Speech.Of("Готов к записи", "Ready to record");
        else if (client.Feed.Count == 0) LastText.Text = phase == Phase.Done ? Speech.Of("Речи не было", "There was no speech") : Speech.Of("Слушаю…", "Listening…");
        else
        {
            var row = client.Feed[^1];
            LastText.Inlines.Add(new Run(row.Part.Label)
            {
                FontWeight = FontWeights.SemiBold,
                Foreground = row.Mine ? (Brush)FindResource("Ink") : SpeakerBrush.Find(row.Part.Speaker),
            });
            LastText.Inlines.Add(new Run("  " + MinutesText.Words(row)));
        }
    }

    private static string? Chosen(ComboBox box) => box.SelectedItem is Device { Id.Length: > 0 } device ? device.Id : null;

    private void AllowStart()
    {
        if (DeviceWarning == null) return;
        var mic = Chosen(MicBox) != null;
        var system = Chosen(SystemBox) != null;
        DeviceWarning.Text = (mic, system) switch
        {
            (false, false) => Speech.Of("Нет выбранных устройств звука. Подключите устройство и обновите список.", "No sound devices are selected. Connect a device and refresh the list."),
            (false, true) => Speech.Of("Микрофон не выбран. Ваш голос не будет записан.", "No microphone is selected. Your voice will not be recorded."),
            (true, false) => Speech.Of("Звук компьютера не выбран. Собеседники не будут записаны.", "No computer sound is selected. The others will not be recorded."),
            _ => "",
        };
        Show(DeviceWarning, DeviceWarning.Text != "");
        StartButton.Content = (mic, system) switch
        {
            (true, false) => Speech.Of("Записать только микрофон", "Record only the microphone"),
            (false, true) => Speech.Of("Записать только звук компьютера", "Record only the computer sound"),
            _ => Speech.Of("Начать запись", "Start recording"),
        };
        StartButton.IsEnabled = !starting && !closing && !client.Installing && client.Connected &&
            (mic || system);
    }

    private static void DrawDevices(ComboBox box, IReadOnlyList<Device> devices)
    {
        if (ReferenceEquals(box.Tag, devices)) return;
        var old = box.SelectedItem as Device;
        var items = devices.Append(new Device("", devices.Count > 0 ? Speech.Of("Не записывать", "Do not record") : Speech.Of("Нет доступных устройств", "No devices available"))).ToList();
        var known = box.Tag is IReadOnlyList<Device> { Count: > 0 };
        box.Tag = devices;
        box.ItemsSource = items;
        var index = items.FindIndex(device => device.Id == old?.Id && device.Name == old?.Name);
        box.SelectedIndex = known ? index >= 0 ? index : items.Count - 1 : 0;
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

    /// <summary>Told by the program after an error in the window itself.</summary>
    internal void ShowFault()
    {
        fault = true;
        faultTimer.Stop();
        faultTimer.Start();
        Draw();
    }

    private void ForgetFault()
    {
        fault = false;
        faultTimer.Stop();
        Draw();
    }

    // The icon near the clock

    private TrayState DescribeTray() => TrayState.Describe(Idle ? Phase.Idle : client.Phase, client.CoreLost, Recording,
        StartButton.IsEnabled && Chosen(MicBox) != null && Chosen(SystemBox) != null && preparation is not { Ready: false },
        closing);

    private ShownWindows ShownNow => new(IsVisible && WindowState != WindowState.Minimized,
        minutes is { IsVisible: true, WindowState: not WindowState.Minimized },
        sound.Video is { IsVisible: true, WindowState: not WindowState.Minimized });

    private bool AnyWindowVisible => ShownNow.Any || meeting is { IsVisible: true };

    internal async void FromTaskbar(LaunchAction action)
    {
        if (action == LaunchAction.Show) { ShowFromTray(); return; }
        var from = await Native.TaskbarButtonOrCursor();
        await NavigateTray(action == LaunchAction.Prepare ? TrayAction.Prepare : TrayAction.Records, from, from);
        if (action == LaunchAction.Recent) await OpenRecent();
    }

    private async Task OpenRecent()
    {
        if (closing || client.Installing) return;
        if (client.Calls == null) await client.ListCallsAsync();
        if (client.Calls?.OrderByDescending(call => call.Started).FirstOrDefault() is not { } recent) return;
        var page = Minutes().CallsPage;
        page.Open(recent.Id); // No row ring flight: the window flight is the only motion.
    }

    private async void FromTray(TrayAction action, Rect? from, Rect? sign) => await NavigateTray(action, from, sign);

    private async Task NavigateTray(TrayAction action, Rect? from, Rect? sign)
    {
        if (closing || client.Installing) return;
        switch (action)
        {
            case TrayAction.Prepare:
                if (client.Busy) { ShowFromTray(); if (bar) SetBar(false); break; }
                var newCall = !IsVisible || WindowState == WindowState.Minimized;
                if (newCall) prepareSource = null;
                await DesktopFlight.Arrive(this, HeaderSign, newCall ? from : null, "record", sign, () =>
                {
                    ShowFromTray();
                    PrepareAgain(this, new RoutedEventArgs());
                }, refreshPreview: !Idle || bar);
                break;
            case TrayAction.Records:
                var library = Minutes();
                var newLibrary = !library.IsVisible || library.WindowState == WindowState.Minimized;
                await DesktopFlight.Arrive(library, library.LibrarySign, newLibrary ? from : null, "records", sign,
                    () => OpenMinutes(calls: true), refreshPreview: !library.ShowingCalls);
                break;
            case TrayAction.Start:
                ShowFromTray();
                Start(this, new RoutedEventArgs());
                break;
            case TrayAction.Stop: Stop(this, new RoutedEventArgs()); break;
            case TrayAction.Exit: ExitFromTray(); break;
        }
    }

    private void DrawUpdateDots()
    {
        var newer = support.Updates.State == UpdateState.Available;
        SettingsWindow.UpdateDot(SettingsButton, NewDot, newer);
        minutes?.SetUpdateDot(newer);
        if (trayMenu is { IsVisible: true }) DrawTrayMenu();
    }

    /// <summary>The flower of the program; a red dot on it means that sound is being recorded.</summary>
    private BusyGarden.Wpf.DrawIcon DrawTrayIcon(bool recording) => (canvas, size) =>
    {
        AppIcon.Draw(canvas, size, app.IconColors.First, app.IconColors.Second);
        if (!recording) return;
        var (radius, edge) = (size * 0.3, Math.Max(1, size / 16.0));
        canvas.DrawEllipse(App.Brush(0xFFD1242F), new Pen(Brushes.White, edge), new Point(size - radius - edge / 2, size - radius - edge / 2), radius, radius);
    };

    private void ShowTrayMenu()
    {
        if (trayMenu is null)
        {
            trayMenu = new TrayMenu(Speech.Of("Ромашка", "Busy Daisy")) { Sign = new FlowerSign() };
            trayMenu.Near += item => app.Guard(() => PrepareTray(item.Icon switch
            {
                "settings" => TrayAction.Settings, "records" => TrayAction.Records, "record" => TrayAction.Prepare, _ => TrayAction.None,
            }, trayMenu.Place.Item, trayMenu.Place.Icon));
        }
        DrawTrayMenu();
        trayMenu.Toggle(tray?.Bounds() ?? demoTrayPlace);
    }

    private void DrawTrayMenu()
    {
        var now = DescribeTray();
        var newer = support.Updates.State == UpdateState.Available;
        if (menuShown == (now, newer)) return;
        menuShown = (now, newer);
        var state = now.Tip.Replace(Speech.Of("Ромашка: ", "Busy Daisy: "), "");
        // «Запись не идёт» tells nothing: the state shows only while something happens.
        trayMenu!.SetState(now.Tip == TrayState.Idle ? null : char.ToUpper(state[0]) + state[1..],
            now.Recording ? Speech.Of("Окно звонка можно спрятать — запись идёт дальше", "You can hide the call window, recording goes on") : null);
        trayMenu.Items =
        [
            new(now.MenuRecord is TrayAction.Start or TrayAction.Prepare ? Speech.Of("Начать стенограмму", "Start a transcript") : now.Record, () => Choose(now.MenuRecord))
                { Icon = now.Recording ? "stop" : "record", Enabled = now.MenuRecord != TrayAction.None },
            new(Speech.Of("Записи и файлы", "Recordings and files"), () => Choose(TrayAction.Records)) { Icon = "records" },
            new(Speech.Of("Настройки", "Settings"), () => app.Guard(() => OpenSettingsFromTray(trayMenu.Place.Icon))) { Icon = "settings", Dot = newer ? Speech.Of("есть новая версия", "new version available") : null },
            new(now.Exit, () => Choose(TrayAction.Exit)) { Separated = true },
        ];
        void Choose(TrayAction action) => app.Guard(() => FromTray(action, trayMenu.Place.Item, trayMenu.Place.Icon is { IsEmpty: false } icon ? icon : null));
    }

    /// <summary>A double click on the icon: the call that goes on, otherwise the recordings.</summary>
    private void OpenFromTray()
    {
        trayMenu?.Dismiss();
        if (client.Busy)
        {
            ShowFromTray();
            if (bar) SetBar(false);
        }
        else FromTray(TrayAction.Records, DesktopFlight.TrayBounds(tray?.Bounds() ?? demoTrayPlace), null);
    }

    private void PrepareTray(TrayAction action, Rect? from, Rect? sign)
    {
        if (closing || client.Installing || !RayMotion.Current.Allows(RayRole.Morph)) return;
        switch (action)
        {
            case TrayAction.Records:
                var library = Minutes();
                DesktopFlight.Prepare(library, library.LibrarySign, library.Show, from, sign);
                break;
            case TrayAction.Prepare when !client.Busy:
                DesktopFlight.Prepare(this, HeaderSign, Show, from, sign);
                break;
        }
    }

    private void OpenSettingsFromTray(Rect item)
    {
        if (closing || client.Installing) return;
        var owner = minutes is { IsVisible: true, WindowState: not WindowState.Minimized } ? (Window)minutes : this;
        // Out of the menu, which is gone by the time it closes: then back into the icon near the clock.
        Rect? from = item;
        settings.Open(owner, support.Updates.State == UpdateState.Available ? SettingsSection.Update : SettingsSection.Recording, window => window.OpenFrom(() =>
        {
            var place = from ?? DesktopFlight.TrayBounds(tray?.Bounds() ?? demoTrayPlace);
            from = null;
            return place;
        }));
    }

    // Transition 2: the models are there, the download window flies into the tray and the records open.
    private async void ModelsArrived()
    {
        if (!firstRun || preparation is not { Ready: true, Busy: false } || client.Busy) return;
        firstRun = false;
        if (IsVisible && WindowState == WindowState.Normal && RayMotion.Current.Allows(RayRole.Morph))
            await DesktopFlight.Depart(this, HeaderSign, DesktopFlight.TrayBounds(tray?.Bounds() ?? demoTrayPlace));
        Hide();
        OpenMinutes(calls: true);
        DrawTray();
    }

    internal void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
        if (LiveCallUi.IsLive(client.Phase)) RecordFlash.Play(RecordDot);
    }

    // #103 transition 59: a second launch raises what is there, without animation.
    internal void RaiseFromSecondCopy()
    {
        if (closing) return;
        BringBack(WindowsHiding.Raise(ShownNow, hiddenWindows, client.Busy));
        DrawTray();
    }

    internal void RemoveTrayIcon() => tray?.Dispose();

    // Actions

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (MinutesStrip.MenuOpen) { MinutesStrip.CloseMenu(); e.Handled = true; return; }
            if (Feed.MenuOpen) { Feed.CloseMenu(); e.Handled = true; return; }
            if (Idle) { e.Handled = true; Close(); return; }
        }
        if (!MinutesStrip.MenuOpen && !Idle) Feed.Shortcut(e);
    }

    private void OpenCalls(object sender, RoutedEventArgs e)
    {
        if (client.Busy && !bar && client.Phase != Phase.Saving) SetBar(true);
        OpenMinutes(calls: true);
        if (!client.Busy) HideCall();
    }

    /// <summary>Files go to the window of recordings. During a call they only wait in the queue, and this window tells about them.</summary>
    private void Import(FileChoice choice)
    {
        if (closing) return;
        if (client.Busy)
            Run(async () =>
            {
                var outcome = await files.ImportAsync(choice);
                if (outcome is { Open: null, Strip: null, Notice: { } why }) Fail(why);
                else if (outcome.Strip != null) Minutes().ShowAdded(outcome.Strip);
            });
        else
        {
            OpenMinutes(calls: true);
            Minutes().Import(choice);
        }
    }

    private MinutesWindow Minutes() => minutes ??= CreateMinutes();

    private MinutesWindow CreateMinutes()
    {
        var window = new MinutesWindow(client, sound, files,
            button => OpenSettings(button, SettingsSection.Minutes), () => starting)
        {
            PrepareCall = () =>
            {
                ShowFromTray();
                prepareSource = () => minutes is { IsVisible: true } m ? DesktopFlight.ScreenBounds(m.NewCallButton) : null;
                if (client.Busy) { if (bar) SetBar(false); }
                else PrepareAgain(this, new RoutedEventArgs());
            },
            RecordsShown = () => { if (client.Busy && !bar && client.Phase != Phase.Saving) SetBar(true); },
            VisibilityChanged = DrawTray,
            TrayTarget = () => DesktopFlight.TrayBounds(tray?.Bounds() ?? demoTrayPlace),
            SettingsOpening = button => OpenSettings(button, support.Updates.State == UpdateState.Available
                ? SettingsSection.Update : SettingsSection.Recording),
        };
        window.SetUpdateDot(support.Updates.State == UpdateState.Available);
        return window;
    }

    private void ShowSavingRing(IReadOnlyList<(Rect Bounds, ImageSource Image)> rings)
    {
        Loading.BeginAnimation(OpacityProperty, null);
        Loading.Ring.Share = 1;
        Loading.Say(Speech.Of("Сохраняем звонок", "Saving the call"), "SectionSize"); // Words, not a number: they must fit inside the ring.
        Loading.Hint = ""; // It is about the start of a call.
        Show(Loading, true);
        Loading.StagesShown = false;
        // The loading panel has no background: the conversation must not show through the ring (#132).
        Feed.Visibility = Visibility.Hidden;
        if (rings.Count == 0) return;
        UpdateLayout();
        gathering = DesktopFlight.Gather(rings, Loading.Ring);
    }

    private List<(Rect Bounds, ImageSource Image)> CaptureSoundRings()
    {
        var rings = new List<(Rect, ImageSource)>();
        foreach (var ring in new[] { MicRing, SystemRing })
            if (DesktopFlight.ScreenBounds(ring) is { } bounds && DesktopFlight.CaptureElement(ring) is { } image)
                rings.Add((bounds, image));
        return rings;
    }

    private async void CallSaved()
    {
        try
        {
            if (closing || client.Busy || client.Past) return;
            while (barSize != null && RayMotion.Current.Allows(RayRole.Morph) && !closing)
                await Task.Delay(16);
            if (closing || client.Busy || client.Past) return;
            if (!savingShown && IsVisible && RayMotion.Current.Allows(RayRole.Morph))
            {
                var rings = CaptureSoundRings();
                Show(Meters, false);
                ShowSavingRing(rings);
            }
            await gathering;
            if (closing || client.Busy || client.Past) return;
            await Minutes().CallSaved(this, Loading.Ring, meeting, HideCall);
        }
        catch (CoreException error) { Fail(error.Message); }
        finally
        {
            if (!closing) meeting?.CloseForGood();
            meeting = null;
            savingShown = false;
            finalizingCall = false;
            if (!closing && !client.Busy)
            {
                HideCall();
                setup = true;
                Draw();
            }
        }
    }

    private void OpenMinutes(bool calls)
    {
        if (closing) return;
        Minutes().Open(calls);
    }

    private void Start(object sender, RoutedEventArgs e) => Run(async () =>
    {
        if (starting || closing || client.Installing) return;
        var rings = Setup.IsVisible && RayMotion.Current.Allows(RayRole.Morph)
            ? new[] { SetupMicRing, SetupSystemRing }.Select(ring =>
                (Center: ring.TranslatePoint(new Point(ring.ActualWidth / 2, ring.ActualHeight / 2), Card),
                    Width: ring.ActualWidth)).ToArray() : null;
        starting = true;
        sound.Stop(); // Or the recording would begin with it.
        minutes?.StopDetachedSound();
        AllowStart();
        var (mic, system) = (Chosen(MicBox), Chosen(SystemBox));
        var previousTracks = recordingTracks;
        var started = false;
        recordingTracks = (mic != null, system != null);
        heardMic = heardSystem = Stopwatch.GetTimestamp();
        foreach (var ring in new[] { MicRing, SystemRing, BarMicRing, BarSystemRing }) ring.Clear();
        try
        {
            var keeper = (MinutesBox.SelectedItem as Keeper)?.Model?.Id;
            started = await client.StartAsync(mic, system, ChosenMinutes());
            if (started)
            {
                setup = false;
                if (minutes is { IsVisible: true }) minutes.WindowState = WindowState.Minimized;
                Feed.Reset(fromStart: false);
                ConsentBox.IsChecked = false; // It was given for this call only.
                DrawConsent();
                if (keeper != app.Options.Minutes) app.SaveOptions(app.Options with { Minutes = keeper });
            }
        }
        finally
        {
            starting = false;
            minutes?.StopDetachedSound();
            settings.UpdateWorkChanged();
            if (!started) recordingTracks = previousTracks;
            Draw();
            if (started && rings != null && RayMotion.Current.Allows(RayRole.Morph))
            {
                UpdateLayout();
                GrowRing(MicRing, rings[0]);
                GrowRing(SystemRing, rings[1]);
            }
            minutes?.RefreshArchive();
        }
    });

    private void GrowRing(SoundRing ring, (Point Center, double Width) from)
    {
        if (!ring.IsVisible || ring.ActualWidth <= 0) return;
        var center = ring.TranslatePoint(new Point(ring.ActualWidth / 2, ring.ActualHeight / 2), Card);
        var scale = new ScaleTransform(1, 1);
        var move = new TranslateTransform();
        ring.RenderTransformOrigin = new Point(.5, .5);
        ring.RenderTransform = new TransformGroup { Children = { scale, move } };
        var duration = TimeSpan.FromSeconds(MotionTimings.Seconds("grow-ring"));
        var size = from.Width / ring.ActualWidth;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(size, 1, duration));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(size, 1, duration));
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from.Center.X - center.X, 0, duration));
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from.Center.Y - center.Y, 0, duration));
    }

    private void Stop(object sender, RoutedEventArgs e)
    {
        ShowFromTray();
        if (bar) SetBar(false);
        Run(client.Phase == Phase.SaveFailed ? client.RetrySaveAsync : client.StopAsync);
    }

    private void Undo(object sender, RoutedEventArgs e) => Run(client.UndoAsync);

    private void RefreshDevices(object sender, RoutedEventArgs e) => Run(client.RefreshDevicesAsync);

    private void DeviceChosen(object sender, SelectionChangedEventArgs e) => AllowStart();

    private void PrepareAgain(object sender, RoutedEventArgs e)
    {
        setup = true;
        if (bar) SetBar(false);
        Draw();
        Run(client.RefreshDevicesAsync);
    }

    private void OpenFeedback(object sender, RoutedEventArgs e) => OpenSettings((Button)sender, SettingsSection.Feedback);

    private void OpenSettings(object sender, RoutedEventArgs e) => OpenSettings((Button)sender,
        support.Updates.State == UpdateState.Available ? SettingsSection.Update : SettingsSection.Recording);

    private void OpenUpdates(object sender, RoutedEventArgs e) => OpenSettings((Button)sender, SettingsSection.Update);

    private void OpenSettings(Button from, SettingsSection section, string? message = null)
    {
        if (closing) return;
        ClosePopups();
        settings.Open(Window.GetWindow(from) ?? this, section, window => window.OpenFrom(from), from == TellButton || message != null, message);
    }

    private void ClosePopups()
    {
        Feed.CloseMenu();
        MinutesStrip.CloseMenu();
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(client.Folder))
            Process.Start(new ProcessStartInfo(client.Folder) { UseShellExecute = true })?.Dispose();
        else
            Fail(Speech.Of("Папка записи не найдена.", "The folder of the recording was not found."));
    }

    private void CopyAll(object sender, RoutedEventArgs e) => MinutesWindow.Copy(MinutesText.Copy(client.Feed), CopyButton, Speech.Of("Скопировать", "Copy"));

    // Window

    private void DragWindow(object sender, MouseButtonEventArgs e)
    {
        FinishBarMotion();
        if (e.ClickCount == 2 && !Idle && client.Phase != Phase.Saving) SetBar(!bar);
        else
        {
            DragMove();
            SavePlace();
        }
    }

    private void PlaceInCorner()
    {
        var area = SystemParameters.WorkArea;
        if (!bar) Height = Math.Min(Height, area.Height - 40);
        (Left, Top) = (area.Right - Width - 12, area.Top + 20);
    }

    private void SavePlace()
    {
        FinishBarMotion();
        // A minimized window reports a place outside every screen.
        var place = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (place.IsEmpty || !double.IsFinite(place.Left) || !double.IsFinite(place.Top)) return;
        var size = bar ? panel : place.Size;
        var position = bar ? panelPosition : place.Location;
        app.SaveOptions(app.Options with { Left = position.X, Top = position.Y, Width = size.Width, Height = size.Height, Bar = false });
    }

    private void ToggleHidden()
    {
        if (AnyWindowVisible)
        {
            // #103 transition 66: every window at once, no animation.
            hiddenWindows = ShownNow;
            meetingHidden = meeting is { IsVisible: true };
            if (meetingHidden) meeting?.Hide();
            if (IsVisible) Native.HideQuietly(this);
            if (minutes is { IsVisible: true }) Native.HideQuietly(minutes);
            if (sound.Video is { IsVisible: true } video) Native.HideQuietly(video);
        }
        else BringBack(WindowsHiding.Return(hiddenWindows, client.Busy)); // #103 transition 67
        DrawTray();
    }

    private void BringBack(ShownWindows back)
    {
        if (back.Video) sound.Video?.Open();
        if (back.Call) ShowFromTray();
        if (back.Records)
        {
            // A minimized window is still visible to WPF: it keeps its page.
            if (minutes is { IsVisible: true }) minutes.Restore();
            else OpenMinutes(calls: true);
        }
        meetingHidden = false;
        DrawMeeting();
        hiddenWindows = default;
    }

    private void ToggleBar(object sender, RoutedEventArgs e) => SetBar(!bar);

    private void SetBar(bool value)
    {
        if (bar == value) return;
        FinishBarMotion();
        var from = new Rect(Left, Top, Width, Height);
        var stripPosition = value ? Native.StripPosition(this, BarWidth) : null;
        ClosePopups();
        if (value)
        {
            panel = new Size(Width, Height);
            panelPosition = new Point(Left, Top);
            panelPixels = WindowState == WindowState.Normal ? Native.WindowLocation(this) : null;
        }
        bar = value;
        (MinWidth, MinHeight, MaxHeight) = (0, 0, double.PositiveInfinity);
        (Width, Height) = bar ? (BarWidth, BarHeight) : (panel.Width, panel.Height);
        barSize = (Width, Height);
        var position = bar ? stripPosition : panelPixels;
        var sameMonitor = true;
        if (position is { } pixels && WindowState == WindowState.Normal)
            sameMonitor = Native.MoveTo(this, pixels);
        else if (bar)
        {
            var area = SystemParameters.WorkArea;
            (Left, Top) = (area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top);
        }
        else (Left, Top) = (panelPosition.X, panelPosition.Y);
        Card.CornerRadius = Shadow.CornerRadius = new CornerRadius(bar ? 26 : 14);
        FoldIcon.RenderTransform = new RotateTransform(bar ? 180 : 0);
        var label = bar ? Speech.Of("Развернуть", "Expand") : Speech.Of("Свернуть в полосу", "Fold into a bar");
        FoldButton.ToolTip = label;
        AutomationProperties.SetName(FoldButton, label);
        Draw();
        Feed.Resized(still: bar);
        if (sameMonitor && IsVisible && WindowState == WindowState.Normal && RayMotion.Current.Allows(RayRole.Morph))
        {
            var duration = TimeSpan.FromSeconds(Timings.Get("bar").Seconds);
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var height = new DoubleAnimation(from.Height, Height, duration) { EasingFunction = ease };
            height.Completed += (_, _) =>
            {
                FinishBarMotion();
                if (client.Phase == Phase.Saving) Draw();
            };
            BeginAnimation(WidthProperty, new DoubleAnimation(from.Width, Width, duration) { EasingFunction = ease });
            BeginAnimation(LeftProperty, new DoubleAnimation(from.Left, Left, duration) { EasingFunction = ease });
            BeginAnimation(TopProperty, new DoubleAnimation(from.Top, Top, duration) { EasingFunction = ease });
            BeginAnimation(HeightProperty, height);
        }
        else FinishBarMotion();
    }

    private void FinishBarMotion()
    {
        foreach (var property in new[] { WidthProperty, HeightProperty, LeftProperty, TopProperty })
            BeginAnimation(property, null);
        var current = (Width, Height);
        var size = BarMotionSize.Choose(barSize, current);
        if (size != current) (Width, Height) = size;
        barSize = null;
        (MinWidth, MinHeight, MaxHeight) = bar ? (480, BarHeight, BarHeight) : (404, 380, double.PositiveInfinity);
        PlaceMeeting();
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private Func<Rect?>? prepareSource;
    private bool flyingBack;

    // #123 transition 46: closing the preparation shrinks into the button it came from, or the tray.
    private async Task CloseCall()
    {
        if (flyingBack) return;
        flyingBack = true;
        try
        {
            if (IsVisible && WindowState == WindowState.Normal)
            {
                if (bar) SetBar(false);
                SavePlace();
                var to = FlightTargetRect.Choose(prepareSource?.Invoke(), DesktopFlight.TrayBounds(tray?.Bounds() ?? demoTrayPlace));
                await DesktopFlight.Depart(this, HeaderSign, to);
            }
        }
        finally
        {
            flyingBack = false;
            HideCall();
        }
    }

    private void HideCall()
    {
        if (bar) SetBar(false);
        SavePlace();
        Hide();
        DrawTray();
    }

    private async Task RestartAfterUpdate()
    {
        try
        {
            var target = DesktopFlight.TrayBounds(tray?.Bounds() ?? demoTrayPlace);
            if (settings.IsVisible) await settings.LeaveAsync();
            else if (minutes is { IsVisible: true }) await DesktopFlight.Depart(minutes, minutes.LibrarySign, target);
            else if (IsVisible) await DesktopFlight.Depart(this, HeaderSign, target);
        }
        finally { ExitProgram(); }
    }

    private void ExitProgram()
    {
        exitRequested = true;
        Close();
    }

    /// <summary>The installer asks: saves the call and exits without questions.</summary>
    internal void ExitForInstaller()
    {
        exitConfirmed = true;
        ExitProgram();
    }

    // #103 transitions 64 and 65: unfinished work asks first; "No" leaves the program working near the clock.
    private void ExitFromTray()
    {
        var pending = ExitPlan.Pending(client.Phase, client.FileJob is { Active: true }, client.Minutes?.State);
        if (pending.Count == 0) { ExitProgram(); return; }
        Native.Notice(app.Options.HideFromCapture, ExitPlan.Question(pending), Speech.Of("Выйти из Ромашки?", "Exit Busy Daisy?"),
            yes: () => Dispatcher.BeginInvoke(() => app.Guard(() =>
            {
                exitConfirmed = true;
                ExitProgram();
            })));
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (closed) return;
        // Closing the channel makes the core save the call. The window shows this until the core exits.
        e.Cancel = true;
        if (closing) return;
        if (!exitRequested)
        {
            if (client.Busy) { if (!bar && client.Phase != Phase.Saving) SetBar(true); }
            else _ = Dispatcher.BeginInvoke(() => app.Guard(() => _ = CloseCall()));
            return;
        }
        if (client.Phase == Phase.SaveFailed && !exitConfirmed && MessageBox.Show(this,
                Speech.Of("Запись ещё не сохранена. При закрытии часть звука или текста может потеряться. Закрыть окно?", "The recording is not saved yet. If you close now, part of the sound or text may be lost. Close the window?"),
                Speech.Of("Ошибка сохранения", "Could not save"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        closing = true;
        // None of this may get in the way of saving the call.
        app.Guard(sound.Stop);
        app.Guard(settings.CloseWithOwner);
        app.Guard(() => trayMenu?.CloseForGood());
        app.Guard(DesktopFlight.ClearPrepared); // A hidden prepared layer would keep the program alive.
        app.Guard(() => minutes?.CloseForGood());
        app.Guard(() => meeting?.CloseForGood());
        app.Guard(SavePlace);
        app.Guard(() => preparation?.Stop()); // It continues from the same place next time.
        app.Guard(Draw);
        await channel.DisposeAsync();
        try { await listening; } // The last outcome is written there.
        catch (Exception error) when (!FaultGuard.Fatal(error)) { app.Report(error); }
        closed = true;
        RemoveTrayIcon();
        _ = Dispatcher.BeginInvoke(Close); // A dead core gets here while the window is still inside this event.
    }
}
