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
using AppSupport;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Draws <see cref="CallClient"/> and turns clicks into its commands. Call data is never kept here.</summary>
public partial class OverlayWindow : Window
{
    private sealed record Keeper(MinutesModel? Model)
    {
        public override string ToString() => Model?.Name ?? "Не вести";
    }

    private const double BarWidth = 652, BarHeight = 86; // With 16 on each side for the shadow.
    private const double SideBySide = 760, MinutesWidth = 340;
    private readonly CallClient client;
    private readonly ICoreChannel channel;
    private readonly DispatcherTimer failureTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly App app = (App)Application.Current;
    private readonly CallSupport support;
    private readonly Preparation? preparation;
    private readonly SettingsWindow settings;
    private Task listening = Task.CompletedTask;
    private Size panel;
    private (bool Mic, bool System)? recordingTracks;
    private long heardMic = Stopwatch.GetTimestamp(), heardSystem = Stopwatch.GetTimestamp();
    private bool bar, setup, starting, follow = true, resizing, closing, closed;
    private string failure = "";
    private ScrollViewer? scroll;
    private IReadOnlyList<Stage>? drawnStages;
    private IReadOnlyList<MinutesModel>? offered;
    private (int Utterance, int Offset, double Top)? reading;

    /// <param name="preparation">Null for an invented call, which needs no models.</param>
    public OverlayWindow(CallClient client, ICoreChannel channel, CallSupport support, Preparation? preparation)
    {
        (this.client, this.channel, this.support, this.preparation) = (client, channel, support, preparation);
        InitializeComponent();
        settings = new SettingsWindow(client, preparation, support);
        settings.UpdateChanged += Draw;
        if (preparation != null)
        {
            PreparationScreen.Use(preparation);
            preparation.Changed += Draw;
        }
        support.Watch(client);
        FeedList.ItemsSource = client.Feed;
        MinutesList.Use(client, Run);
        MinutesList.Chosen += ShowWords;
        MinutesStrip.Use(client, Run);
        MinutesStrip.Connect += button => OpenSettings(button, SettingsSection.Minutes);
        Conversation.SizeChanged += (_, change) => { if (change.WidthChanged) DrawMinutes(); };
        var preferences = app.Options;
        (Width, Height) = (preferences.Width ?? Width, preferences.Height ?? Height);
        PlaceInCorner();
        if (preferences.Bar) SetBar(true);
        if (preferences is { Left: { } left, Top: { } top }) (Left, Top) = (left, top);
        client.PropertyChanged += (_, _) => Draw();
        client.FeedChanging += RememberPosition;
        client.Metered += Meter;
        failureTimer.Tick += (_, _) => Fail("");
        app.ThemeChanged += () => { FeedList.Items.Refresh(); Draw(); };
        StateChanged += (_, _) => Draw();
        PreviewKeyDown += Shortcut;
        Loaded += async (_, _) =>
        {
            if (!Native.OnScreen(Card.PointToScreen(new Point(Card.ActualWidth / 2, 26)))) PlaceInCorner();
            if (Native.OnHotkey(this, preferences.Hotkey, ToggleHidden))
                HideButton.ToolTip = $"Спрятать или вернуть: {preferences.Hotkey}";
            else
                Fail($"Сочетание {preferences.Hotkey} занято другой программой, спрятать окно им не получится.");
            // A build made by hand asks only when the update screen is opened.
            if (support.App.Version.Released) _ = settings.CheckUpdatesAsync();
            if (preparation != null) _ = preparation.LoadAsync();
            await (listening = Listen());
        };
        Draw();
    }

    private async Task Listen()
    {
        try { await client.RunAsync(); }
        catch (IOException) { } // Shown as a lost core.
        await support.CoreEndedAsync(channel);
    }

    // Drawing

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void Draw()
    {
        var phase = setup ? Phase.Idle : client.Phase;
        var idle = phase == Phase.Idle;
        var panelVisible = !bar && WindowState != WindowState.Minimized;
        Show(RecordDot, !idle);
        RecordDot.SetResourceReference(Shape.FillProperty, (phase is Phase.Loading or Phase.Live) && !client.CoreLost ? "Record" : "Muted");
        ClockText.Text = idle ? "Стенограф" : CallTime.Format(client.Elapsed.TotalSeconds);
        Show(StopButton, client.Busy);
        StopButton.IsEnabled = phase != Phase.Saving && !client.CoreLost;
        StopButton.Content = phase == Phase.Saving ? "Сохраняем…" : "Остановить";
        Show(AgainButton, phase == Phase.Done && !client.CoreLost);

        var problems = ProblemList().ToList();
        var reportable = client.CoreLost || client.Notices.Any(notice => notice.Level == "error");
        var warning = failure != "" || reportable;
        Problems.SetResourceReference(Border.BackgroundProperty, warning ? "WarningTint" : "Tint");
        ProblemText.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Ink");
        ProblemText.Text = string.Join("\n", problems);
        Show(Problems, problems.Count > 0 && !bar);
        Show(TellButton, reportable);
        Show(UnmuteButton, client.Microphone is { LeftOff: true } && !client.CoreLost);
        Show(WriteButton, !bar);
        var prepared = preparation is not { Ready: false };
        Show(Setup, idle && prepared && panelVisible);
        Show(PreparationScreen, idle && !prepared && panelVisible);
        Show(Conversation, !idle && panelVisible);
        Show(Foot, !bar);
        DrawDevices(MicBox, client.Microphones);
        DrawDevices(SystemBox, client.Outputs);
        AllowStart();

        SystemDraft.Text = client.SystemDraft;
        MicDraft.Text = client.MicDraft;
        Show(SystemDraft, client.SystemDraft != "");
        Show(MicDraft, client.MicDraft != "");
        DrawActivity(phase);
        DrawStages();
        OfferMinutes();
        DrawMinutes();
        DrawLoading(phase == Phase.Loading);
        Show(EmptyText, client.Feed.Count == 0 && Loading.Visibility != Visibility.Visible);
        EmptyText.Text = phase == Phase.Done ? "В этой записи нет речи." : "Слушаю. Текст появится через пару секунд после фразы.";
        var newer = support.Updates.State == UpdateState.Available;
        Show(NewDot, newer);
        var settingsName = newer ? "Настройки, есть обновление" : "Настройки";
        SettingsButton.ToolTip = settingsName;
        AutomationProperties.SetName(SettingsButton, settingsName);
        Show(VersionButton, idle);
        VersionButton.Content = newer ? "Есть обновление" : $"Версия {support.App.Version.Product}";
        VersionButton.SetResourceReference(ForegroundProperty, newer ? "AccentText" : "Muted");
        Show(UndoButton, !idle && client.CanUndo);
        Show(FolderButton, phase == Phase.Done && client.Folder != null);
        Show(CopyButton, !idle && (ReadingMinutes ? client.MinuteItems.Count : client.Feed.Count) > 0);
        Show(MinutesStrip, !idle && panelVisible && client.MinutesModels.Count > 0);
        StatusText.Text = Status(phase);
        DrawLast(phase, problems);
    }

    // Minutes

    private bool MinutesKept => client.Minutes is { On: true } || client.MinuteItems.Count > 0;
    private bool Wide => Conversation.ActualWidth >= SideBySide;
    /// <summary>The minutes are the only thing in view.</summary>
    private bool ReadingMinutes => MinutesKept && !Wide && MinutesTab.IsChecked == true;

    private void DrawMinutes()
    {
        MinutesList.Draw();
        MinutesStrip.Draw();
        var beside = MinutesKept && Wide;
        Show(Tabs, MinutesKept && !Wide);
        Show(MinutesPane, beside || ReadingMinutes);
        Show(FeedPane, !ReadingMinutes);
        Grid.SetColumn(MinutesPane, beside ? 1 : 0);
        Grid.SetColumnSpan(MinutesPane, beside ? 1 : 2);
        Grid.SetColumnSpan(FeedPane, beside ? 1 : 2);
        MinutesPane.BorderThickness = new Thickness(beside ? 1 : 0, 0, 0, 0);
        MinutesColumn.Width = new GridLength(beside ? MinutesWidth : 0);
        var open = client.MinuteItems.Count(item => item.Open);
        OpenCount.Text = $"{open}";
        Show(OpenBadge, open > 0);
        AutomationProperties.SetName(MinutesTab, open > 0 ? $"Главное, вопросов без ответа: {open}" : "Главное");
    }

    private void TabChosen(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Draw();
    }

    /// <summary>Before a call: the previous choice, but the consent is asked for again.</summary>
    private void OfferMinutes()
    {
        Show(MinutesSetup, client.MinutesModels.Count > 0);
        if (ReferenceEquals(offered, client.MinutesModels)) return;
        var before = offered == null ? app.Options.Minutes : (MinutesBox.SelectedItem as Keeper)?.Model?.Id;
        offered = client.MinutesModels;
        var keepers = offered.Where(model => model.Ready).Select(model => new Keeper(model)).Prepend(new Keeper((MinutesModel?)null)).ToList();
        MinutesBox.ItemsSource = keepers;
        MinutesBox.SelectedIndex = Math.Max(0, keepers.FindIndex(keeper => keeper.Model?.Id == before));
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
        ConsentText.Text = $"Разрешаю отправлять текст этого звонка в {model?.Name}";
        MinutesNote.Text = model switch
        {
            null => "",
            { Cloud: false } => "Текст остаётся на этом компьютере. Находит заметно меньше, чем Gemini.",
            _ when ConsentBox.IsChecked == true => "Звук остаётся на компьютере.",
            _ => "Без разрешения запись пойдёт без протокола.",
        };
        Show(MinutesNote, MinutesNote.Text != "");
    }

    private MinutesRequest? ChosenMinutes() => (MinutesBox.SelectedItem as Keeper)?.Model switch
    {
        { Cloud: true } cloud => ConsentBox.IsChecked == true ? new(cloud.Id, Consent: true) : null,
        { } local => new(local.Id, Consent: false),
        null => null,
    };

    private void OpenMinutesSettings(object sender, RoutedEventArgs e) => OpenSettings((Button)sender, SettingsSection.Minutes);

    /// <summary>Scrolls the conversation to the words of an item and marks them for a moment.</summary>
    private void ShowWords(MinuteItem item)
    {
        if (client.FindRow(item.Utterance, item.Offset) is not { } row) return;
        FeedTab.IsChecked = true;
        (follow, reading) = (false, null);
        Dispatcher.BeginInvoke(() =>
        {
            var index = client.Feed.IndexOf(row);
            if (index < 0 || Find<VirtualizingStackPanel>(FeedList) is not { } list) return;
            list.BringIndexIntoViewPublic(index);
            FeedList.UpdateLayout();
            if (FeedList.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter place || scroll == null) return;
            // A row at the very edge is easy to miss.
            var top = place.TranslatePoint(default, scroll).Y;
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + top - Math.Max(0, (scroll.ViewportHeight - place.ActualHeight) / 3));
            if (FeedList.ItemTemplate.FindName("Bubble", place) is not Border bubble) return;
            var light = new SolidColorBrush(((SolidColorBrush)FindResource("Accent")).Color) { Opacity = 0.25 };
            var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(0.6)) { BeginTime = TimeSpan.FromSeconds(1.6) };
            fade.Completed += (_, _) => bubble.ClearValue(Border.BackgroundProperty);
            bubble.Background = light;
            light.BeginAnimation(Brush.OpacityProperty, fade);
        }, DispatcherPriority.Loaded);
    }

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child as T is { } found || (found = Find<T>(child)) != null) return found;
        }
        return null;
    }

    private void DrawLoading(bool loading)
    {
        if (loading)
        {
            Loading.BeginAnimation(OpacityProperty, null);
            Show(Loading, true);
        }
        else if (client.Feed.Count > 0)
        {
            Show(Loading, false); // The text matters more than the ending.
        }
        else if (Loading.Visibility == Visibility.Visible && !Loading.HasAnimatedProperties)
        {
            // The ring closes and gathers into the logo before the conversation takes its place.
            LoadingRing.Share = 1;
            LoadingText.Text = "100%";
            var leave = new DoubleAnimation(0, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 350 : 0))
                { BeginTime = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 1600 : 0) };
            leave.Completed += (_, _) => { if (client.Phase != Phase.Loading) Show(Loading, false); };
            Loading.BeginAnimation(OpacityProperty, leave);
        }
    }

    private void DrawActivity(Phase phase)
    {
        var showSound = client.Busy && !client.CoreLost && WindowState != WindowState.Minimized;
        Show(Meters, showSound && !bar);
        Show(BarRings, showSound && bar);
        DrawSoundState();
        var size = Size(client.WrittenBytes);
        SavedText.Text = client.CoreLost ? $"До остановки записано {size}" : phase switch
        {
            Phase.Saving => $"Сохраняем звук и текст, {size}",
            Phase.Done => $"В папке две дорожки звука и текст, {size}",
            _ => $"Пишем на диск: {size}",
        };
        Show(MemoryPanel, client.Memory != null && !client.CoreLost);
        if (client.Memory is not { } memory) return;
        var own = memory.Core + (client.LocalProcessing ? Environment.WorkingSet : 0);
        MemoryText.Text = $"Память {Size(own)}";
        MemoryUsed.Width = 72.0 * memory.Used / memory.Total;
        MemoryOwn.Width = Math.Max(4, 72.0 * own / memory.Total);
        var low = memory.Total - memory.Used < 2L << 30;
        MemoryText.SetResourceReference(TextBlock.ForegroundProperty, low ? "Warning" : "Muted");
        MemoryPanel.ToolTip = $"Программа занимает {Size(own)}.\nВсего занято {Size(memory.Used)} из {Size(memory.Total)}." +
                              (low ? "\nПамяти мало, распознавание может замедлиться." : "");
    }

    private void Meter(double mic, double system)
    {
        if (recordingTracks is { Mic: false } || MicOff) mic = 0;
        if (recordingTracks is { System: false }) system = 0;
        var now = Stopwatch.GetTimestamp();
        if (SoundState.Audible(mic)) heardMic = now;
        if (SoundState.Audible(system)) heardSystem = now;
        MicRing.Push(mic);
        SystemRing.Push(system);
        BarMicRing.Push(mic);
        BarSystemRing.Push(system);
        LoadingRing.Push(Math.Max(mic, system));
        if (Meters.IsVisible || BarRings.IsVisible) DrawSoundState();
    }

    private bool MicOff => client.Microphone?.Muted == true;

    private void DrawMicSwitch()
    {
        MicRing.Muted = BarMicRing.Muted = MicOff;
        var name = MicOff ? "Включить микрофон" : "Выключить микрофон для всех программ";
        foreach (var button in new[] { MicButton, BarMicButton })
        {
            button.IsEnabled = client.Microphone?.Muted != null && client.Phase is Phase.Loading or Phase.Live;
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
        var mic = SoundState.Describe(recordingTracks?.Mic, MicOff, quietMic != null, Stopwatch.GetElapsedTime(heardMic));
        var system = SoundState.Describe(recordingTracks?.System, false, false, Stopwatch.GetElapsedTime(heardSystem));
        MicState.Text = mic;
        SystemState.Text = system;
        MicState.ToolTip = quietMic?.Message;
        if (!bar) return;
        var label = $"Я — {mic}. Собеседники — {system}.";
        BarRings.ToolTip = label;
        AutomationProperties.SetName(BarRings, label);
    }

    private static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} ГБ"
        : bytes >= 10L << 20 ? $"{bytes >> 20} МБ" : $"{bytes / (double)(1L << 20):0.0} МБ";

    private void DrawStages()
    {
        if (ReferenceEquals(drawnStages, client.Stages)) return;
        drawnStages = client.Stages;
        StageList.Children.Clear();
        double done = 0, total = 0;
        foreach (var stage in client.Stages)
        {
            var steps = Math.Max(1, stage.Total);
            total += steps;
            done += stage.State is "ready" or "failed" ? steps : stage.Done;
            var title = stage.Id switch
            {
                "speech" => "Поиск речи",
                "text" => "Расшифровка",
                "speakers" => "Различение голосов",
                _ => stage.Id,
            };
            var state = stage.State switch
            {
                "loading" when stage.Total > 0 => $"{stage.Done} из {stage.Total}",
                "loading" => "загружаем",
                "ready" => "готово",
                "failed" => "не загрузилось",
                _ => "ждёт",
            };
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var detail = new TextBlock { Text = state };
            var color = stage.State switch { "failed" => "Warning", "loading" => "AccentText", _ => "Muted" };
            detail.SetResourceReference(TextBlock.ForegroundProperty, color);
            DockPanel.SetDock(detail, Dock.Right);
            var mark = new Ellipse { Width = 10, Height = 10, StrokeThickness = 2, Margin = new Thickness(0, 1, 10, 0) };
            mark.SetResourceReference(Shape.StrokeProperty, color);
            if (stage.State == "ready") mark.SetResourceReference(Shape.FillProperty, color);
            row.Children.Add(detail);
            row.Children.Add(mark);
            row.Children.Add(new TextBlock { Text = title });
            StageList.Children.Add(row);
        }
        var share = total > 0 ? done / total : 0;
        if (done > 0) share = Math.Max(share, LoadingRing.Share); // A stage may learn its size late. The ring must not go back.
        LoadingRing.Share = share;
        LoadingText.Text = $"{Math.Round(share * 100)}%";
    }

    private IEnumerable<string> ProblemList()
    {
        if (failure != "") yield return failure;
        if (client.CoreLost && !closing) yield return "Обработка остановилась. Перезапустите программу.";
        if (client.Microphone is { LeftOff: true } && !client.CoreLost)
            yield return "Микрофон выключен для всех программ. Он включится сам, когда вы закроете «Стенограф».";
        foreach (var notice in client.Notices) yield return notice.Message;
    }

    private string Status(Phase phase)
    {
        var here = client.LocalProcessing;
        if (!client.Connected && !client.CoreLost) return "Запускаемся…";
        return phase switch
        {
            Phase.Done when client.SpeakersState == "failed" => "Сохранено, собеседники не различены",
            Phase.Done => here ? "Сохранено на диске" : "Сохранено на сервере",
            Phase.Saving when client.SpeakersState == "refining" => "Уточняем собеседников…",
            Phase.Live when client.SpeakersState == "failed" => "Собеседники не различаются, запись идёт",
            Phase.Live when client.Lag >= 3 => $"Текст отстаёт на {client.Lag:0} с",
            _ when here && client.Minutes is { On: true, Cloud: true } => "Звук остаётся на этом компьютере",
            _ => here ? "Всё считается на этом компьютере" : "Звук и текст обрабатываются на сервере",
        };
    }

    private void DrawLast(Phase phase, List<string> problems)
    {
        LastText.Inlines.Clear();
        if (!bar) return;
        if (problems.Count > 0) LastText.Text = problems[0];
        else if (phase == Phase.Idle) LastText.Text = "Готов к записи";
        else if (client.Feed.Count == 0) LastText.Text = phase == Phase.Done ? "Речи не было" : "Слушаю…";
        else
        {
            var row = client.Feed[^1];
            LastText.Inlines.Add(new Run(row.Part.Label)
            {
                FontWeight = FontWeights.SemiBold,
                Foreground = row.Mine ? (Brush)FindResource("Ink") : SpeakerBrush.Find(row.Part.Speaker),
            });
            LastText.Inlines.Add(new Run("  " + Words(row)));
        }
    }

    private static string Words(FeedRow row) => row.Part.Text == "" ? "не распознано" : row.Part.Text;

    private static string? Chosen(ComboBox box) => box.SelectedItem is Device { Id.Length: > 0 } device ? device.Id : null;

    private void AllowStart() =>
        StartButton.IsEnabled = !starting && client.Connected && (Chosen(MicBox) ?? Chosen(SystemBox)) != null;

    private static void DrawDevices(ComboBox box, IReadOnlyList<Device> devices)
    {
        if (ReferenceEquals(box.Tag, devices)) return;
        var old = box.SelectedItem as Device;
        var items = devices.Append(new Device("", devices.Count > 0 ? "Не записывать" : "Нет доступных устройств")).ToList();
        var known = box.Tag is IReadOnlyList<Device> { Count: > 0 };
        box.Tag = devices;
        box.ItemsSource = items;
        box.SelectedIndex = known ? Math.Max(0, items.FindIndex(device => device.Id == old?.Id)) : 0;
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

    // Reading position: new text scrolls only when the end is already in view.

    private void RememberPosition()
    {
        if (reading != null || follow || scroll == null) return;
        for (var i = 0; i < client.Feed.Count; i++)
            if (FeedList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement row &&
                row.TranslatePoint(default, scroll).Y is var top && top + row.ActualHeight > 0)
            {
                reading = (client.Feed[i].Utterance, client.Feed[i].Part.Offset, top);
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
            if (client.Feed[i].Utterance != was.Utterance || client.Feed[i].Part.Offset > was.Offset) continue;
            if (FeedList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement now)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + now.TranslatePoint(default, scroll).Y - was.Top);
            return;
        }
    }

    private void FeedScrolled(object sender, ScrollChangedEventArgs e)
    {
        scroll = (ScrollViewer)sender;
        if (e is { ExtentHeightChange: 0, ViewportHeightChange: 0, ViewportWidthChange: 0 } && !resizing)
            follow = scroll.VerticalOffset >= scroll.ScrollableHeight - 40;
        else if (follow)
            scroll.ScrollToEnd();
        Show(LatestButton, !follow);
    }

    private void GoToLatest(object sender, RoutedEventArgs e)
    {
        follow = true;
        scroll?.ScrollToEnd();
        Show(LatestButton, false);
    }

    // Speaker menu

    private void OpenMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var row = (FeedRow)button.DataContext;
        var current = client.Speakers.FirstOrDefault(speaker => speaker.Id == row.Part.Speaker);
        var others = client.Speakers.Select((speaker, i) => (speaker, key: i < 9 ? $"{i + 1}" : ""))
            .Where(item => item.speaker != current).ToList();
        MenuItems.Children.Clear();
        Control? first = null;
        if (current != null)
        {
            var name = new TextBox
            {
                Text = current.Name, MaxLength = 100, Height = 38, FontSize = 16,
            };
            AutomationProperties.SetName(name, "Имя собеседника");
            name.KeyDown += (_, key) =>
            {
                if (key.Key == Key.Enter && !string.IsNullOrWhiteSpace(name.Text))
                    Choose(() => client.RenameAsync(current.Id, name.Text));
            };
            MenuItems.Children.Add(name);
            AddTitle("Enter изменит имя во всех репликах");
            first = name;
        }
        AddTitle("Только эта реплика");
        foreach (var (speaker, key) in others)
            AddChoice(speaker.Name, speaker.Id, () => client.AssignAsync(row, speaker.Id), key);
        AddChoice("Новый собеседник", null, () => client.AssignNewAsync(row));
        if (row.Part.Speaker != null) AddChoice("Не знаю", null, () => client.AssignAsync(row, null));
        if (current != null && others.Count > 0)
        {
            AddTitle("Это тот же человек, что и");
            foreach (var (speaker, _) in others)
                AddChoice(speaker.Name, speaker.Id, () => client.MergeAsync(current.Id, speaker.Id));
        }
        // Rows are redrawn during the call, so the menu is tied to a place and not to the button.
        SpeakerPopup.PlacementTarget = Card;
        SpeakerPopup.PlacementRectangle = new Rect(button.TranslatePoint(default, Card), button.RenderSize);
        SpeakerPopup.IsOpen = true;
        first ??= MenuItems.Children.OfType<Button>().First();
        Dispatcher.BeginInvoke(() => { first.Focus(); (first as TextBox)?.SelectAll(); }, DispatcherPriority.Input);
    }

    private void Choose(Func<Task> command)
    {
        SpeakerPopup.IsOpen = false;
        Run(command);
    }

    private void AddTitle(string text)
    {
        var title = new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(10, 8, 10, 2), TextWrapping = TextWrapping.Wrap };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        MenuItems.Children.Add(title);
    }

    private void AddChoice(string label, int? speaker, Func<Task> command, string key = "")
    {
        var content = new DockPanel();
        var shortcut = new TextBlock { Text = key, FontSize = 13 };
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
        if (e.Key == Key.Escape) SpeakerPopup.IsOpen = false;
    }

    // Actions

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (SpeakerPopup.IsOpen || MinutesStrip.MenuOpen || MinutesList.Editing || setup || client.Phase == Phase.Idle) return;
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Run(client.UndoAsync);
            e.Handled = true;
            return;
        }
        var number = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1
            : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (number < 0 || number >= client.Speakers.Count || Keyboard.Modifiers != ModifierKeys.None) return;
        if (Mouse.DirectlyOver is FrameworkElement { DataContext: FeedRow { Mine: false } row })
            Run(() => client.AssignAsync(row, client.Speakers[number].Id));
    }

    private void Start(object sender, RoutedEventArgs e) => Run(async () =>
    {
        if (starting) return;
        starting = true;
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
                (setup, follow) = (false, true);
                FeedTab.IsChecked = true;
                ConsentBox.IsChecked = false; // It was given for this call only.
                DrawConsent();
                MinutesList.Reset();
                if (keeper != app.Options.Minutes) app.SaveOptions(app.Options with { Minutes = keeper });
            }
        }
        finally
        {
            starting = false;
            if (!started) recordingTracks = previousTracks;
            Draw();
        }
    });

    private void Stop(object sender, RoutedEventArgs e) => Run(client.StopAsync);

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

    private void OpenSettings(Button from, SettingsSection section)
    {
        if (closing) return;
        ClosePopups();
        settings.Open(this, from, section, from == TellButton);
    }

    private void ClosePopups()
    {
        SpeakerPopup.IsOpen = false;
        MinutesStrip.CloseMenu();
        MinutesList.CloseEditor();
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(client.Folder))
            Process.Start(new ProcessStartInfo(client.Folder) { UseShellExecute = true })?.Dispose();
        else
            Fail("Папка записи не найдена.");
    }

    private async void CopyAll(object sender, RoutedEventArgs e)
    {
        var text = ReadingMinutes ? MinutesText.Copy(client.MinuteItems) : string.Join(Environment.NewLine,
            client.Feed.Select(row => $"[{CallTime.Format(row.Part.Start)}] {row.Part.Label}: {Words(row)}"));
        try
        {
            Clipboard.SetText(text);
            CopyButton.Content = "Скопировано";
        }
        catch (ExternalException) { CopyButton.Content = "Не удалось"; }
        await Task.Delay(1500);
        CopyButton.Content = "Скопировать";
    }

    // Window

    private void DragWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) SetBar(!bar);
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
        // A minimized window reports a place outside every screen.
        var place = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        var size = bar ? panel : place.Size;
        app.SaveOptions(app.Options with { Left = place.Left, Top = place.Top, Width = size.Width, Height = size.Height, Bar = bar });
    }

    private void ToggleHidden()
    {
        if (WindowState == WindowState.Minimized) Native.ShowQuietly(this);
        else WindowState = WindowState.Minimized;
    }

    private void ToggleBar(object sender, RoutedEventArgs e) => SetBar(!bar);

    private void SetBar(bool value)
    {
        ClosePopups();
        var right = Left + Width;
        if (value) panel = new Size(Width, Height);
        bar = value;
        (MinWidth, MinHeight, MaxHeight) = bar ? (480, BarHeight, BarHeight) : (404, 380, double.PositiveInfinity);
        (Width, Height) = bar ? (BarWidth, BarHeight) : (panel.Width, panel.Height);
        Left = Math.Max(SystemParameters.VirtualScreenLeft, right - Width);
        Card.CornerRadius = Shadow.CornerRadius = new CornerRadius(bar ? 26 : 14);
        FoldIcon.RenderTransform = new RotateTransform(bar ? 180 : 0);
        var label = bar ? "Развернуть" : "Свернуть в полосу";
        FoldButton.ToolTip = label;
        AutomationProperties.SetName(FoldButton, label);
        Draw();
        // The list measures its rows again after a change of size. That is not the reader scrolling.
        resizing = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (follow) scroll?.ScrollToEnd();
            resizing = bar;
        }, DispatcherPriority.ContextIdle);
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (closed) return;
        // Closing the channel makes the core save the call. The window shows this until the core exits.
        e.Cancel = true;
        if (closing) return;
        closing = true;
        settings.CloseWithOwner();
        SavePlace();
        preparation?.Stop(); // It continues from the same place next time.
        await channel.DisposeAsync();
        await listening; // The last outcome is written there.
        closed = true;
        _ = Dispatcher.BeginInvoke(Close); // A dead core gets here while the window is still inside this event.
    }
}
