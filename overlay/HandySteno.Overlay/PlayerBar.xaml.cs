using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Play and pause, the place and speed of the shown recording. When it cannot sound, it says why instead.</summary>
public partial class PlayerBar : UserControl
{
    private Listening listening = null!;
    private CallClient client = null!;
    private bool placing, dragging;
    private int? voice = -1;
    private bool videoButton = true;
    private string? gardenCall;
    private IReadOnlyList<double>? gardenPeaks;
    private WorkSpeakerPiece[] gardenSpeakers = [];
    private double gardenLength;
    private int demoGardenCursor;
    private readonly GardenFeed gardenFeed = new();
    private bool gardenLive, workSubscribed, gardenFeedReady;
    private string? previewKey;
    private string? previewShownKey;
    private int previewSerial;
    public GardenStrip Garden => GardenView;

    public PlayerBar()
    {
        InitializeComponent();
        VideoSign.State = new RaySignState { Form = RaySignForm.Camera, Count = 12, Quiet = true };
        Garden.Embedded = true;
        Garden.ZoomSeek = time => { dragging = false; listening?.Go(time); };
        Garden.ZoomPreview = time =>
        {
            if (!dragging) Seek.Focus();
            dragging = true;
            Seek.Value = time;
            Garden.PlaybackTime = time;
            Garden.RefreshZoomPosition();
            UpdateKnob();
        };
        Garden.ZoomChanged += () => { ZoomHintText.Text = Garden.ZoomHint; DrawSeams(); UpdateKnob(); };
        TellZoom();
        Garden.Home = () => Glyph.IsVisible && Glyph.ActualWidth > 0
            ? Glyph.TranslatePoint(new Point(Glyph.ActualWidth / 2, Glyph.ActualHeight / 2), Garden) : null;
        Garden.GardenerHome = () => WhoSign.IsVisible && WhoSign.ActualWidth > 0 ? WhoSign.TranslatePoint(WhoSign.GardenerPlace, Garden) : null;
        Garden.GardenerHomeChanged += WhoSign.ShowHome;
        Garden.IsPlaying = () => listening?.Playing == true;
        Garden.LeftHome += Glyph.LeaveHome;
        Garden.CameHome += Glyph.ArriveHome;
        Garden.HomeChanged += Glyph.ShowHome;
        Garden.PlayerChanged += UpdateGardenState;
        Seek.Loaded += (_, _) => UpdateKnob();
        Seek.SizeChanged += (_, _) => UpdateKnob();
        Room.SizeChanged += (_, _) => Widen();
        Overview.Changed += Widen;
        Garden.Room = () => (-shifted, -shifted + Room.ActualWidth);
        Garden.SignChosen += time => { if (Overview.IsVisible && Overview.View.Reveal(time)) Overview.Tell(); };
        Seams.SizeChanged += (_, _) => DrawSeams();
        Seek.PreviewMouseMove += (_, e) => ToolTipService.SetIsEnabled(Seek, Garden.LabelAt(e.GetPosition(Garden)) == null);
        Seek.MouseLeave += (_, _) => ToolTipService.SetIsEnabled(Seek, true);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { Garden.HideAllFrames(); ResetVideoPreview(); people?.Close(); }
            if (!IsVisible && GardenDemoPlayback.Current?.Contains(gardenCall) == true) gardenCall = null;
            if (listening != null) Draw();
        };
        void FocusShift()
        {
            if (Seek.IsKeyboardFocusWithin || Garden.IsKeyboardFocusWithin) Garden.ShowKeyboardFrame();
            else Garden.HideKeyboardFrame();
        }
        Garden.GotKeyboardFocus += (_, _) => FocusShift();
        Garden.LostKeyboardFocus += (_, _) => FocusShift();
        Seek.GotKeyboardFocus += (_, _) => FocusShift();
        Seek.LostKeyboardFocus += (_, _) => FocusShift();
        Controls.SizeChanged += (_, _) => DrawWho();
        Loaded += (_, _) => SubscribeWork(true);
        Unloaded += (_, _) => SubscribeWork(false);
        Seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) =>
        {
            dragging = true;
            Garden.HoldFrame(true);
        }));
        Seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            dragging = false;
            Garden.HoldFrame(false);
            listening.Go(Seek.Value);
            UpdateVideoPreview(Seek.Value);
        }));
    }

    internal void Use(Listening value, CallClient call, bool showVideo = true)
    {
        (listening, client) = (value, call);
        Garden.HideAllFrames();
        Garden.UseFrames(null, null);
        ResetVideoPreview();
        Garden.SpeakerFeed = listening.SpeakerFeed;
        videoButton = showVideo;
        listening.Changed += Draw;
        listening.Moved += Place;
        if (IsLoaded) SubscribeWork(true);
        this.FollowLanguage(() => { TellZoom(); Draw(); });
    }

    private double shifted;

    /// <summary>The scale is as many times wider than its room as the shown part is shorter than the recording.</summary>
    private void Widen()
    {
        const double side = 13; // The margins of the grass inside the strip.
        var view = Overview.View;
        bool whole = view.Whole || !Overview.IsVisible;
        double room = Room.ActualWidth, span = Math.Max(1, room - side * 2) * (whole ? 1 : view.Scale);
        double width = whole ? room : span + side * 2;
        shifted = whole ? 0 : -span * view.From / view.Duration;
        if (Wide.Width != width) { Garden.ResetZoom(); Wide.Width = width; }
        Canvas.SetLeft(Wide, shifted);
        // Heroes fly to the buttons above, so only the sides are cut.
        Room.Clip = whole ? null : new RectangleGeometry(new Rect(0, -400, room, 800));
        Garden.RefreshZoomPosition();
        Garden.RefreshKeyboardFrame();
    }

    private void DrawOverview()
    {
        var view = Overview.View;
        if (view.Duration != listening.Length || overviewCall != client.Id) { view.Use(listening.Length); overviewCall = client.Id; Overview.InvalidateVisual(); }
        bool shown = view.Offered && client.Loudness is { Count: > 0 };
        if (shown) Overview.Peaks = client.Loudness!;
        if (shown == (Overview.Visibility == Visibility.Visible)) { Widen(); return; }
        if (!shown) view.ShowWhole();
        Overview.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        Widen();
    }

    private string? overviewCall;

    // With Ctrl the wheel belongs to the loupe.
    private void Shift(object sender, MouseWheelEventArgs e)
    {
        if (!Overview.IsVisible || Overview.View.Whole || (Keyboard.Modifiers & ModifierKeys.Control) != 0) return;
        Overview.View.MoveTo(Overview.View.From - Overview.View.Length * e.Delta / 120.0 / 8);
        Overview.Tell();
        e.Handled = true;
    }

    private void TellZoom()
    {
        ZoomHintText.Text = Garden.ZoomHint;
        ZoomHintSpace.Text = GardenStrip.FrozenZoomHint;
    }

    private void SubscribeWork(bool on)
    {
        if (client == null || on == workSubscribed) return;
        workSubscribed = on;
        if (on) client.WorkChanged += OnWork;
        else client.WorkChanged -= OnWork;
    }

    // The stream may come from the reading thread: draw on the window's.
    private void OnWork(object? sender, WorkUpdate update) => Dispatcher.BeginInvoke(() => ApplyWork(update));

    private void ApplyWork(WorkUpdate update)
    {
        if (update.Work.Call == client.Id)
        {
            Estimate(update.Work);
            DrawWho();
            UpdateGardenState();
        }
        var calls = gardenFeed.Map(update);
        // Projects glue several recordings on one scale; their items' work is not drawn yet.
        if (client.Project || update.Work.Call != client.Id || update.Work.Call != gardenCall) return;
        if (GardenDemoPlayback.Current?.Contains(gardenCall) == true) return;
        Garden.ApplyWork(update);
        if (calls.Count == 0) return;
        gardenLive = true;
        foreach (var c in calls)
        {
            switch (c.Action)
            {
                case GardenDemoAction.Queue: Garden.SetQueue(c.Number); break;
                case GardenDemoAction.Loudness: Garden.AddLoudness(c.Number, c.Values!); break;
                case GardenDemoAction.Plow: Garden.SetPlow(c.At, c.Duration); break;
                case GardenDemoAction.Speakers: Garden.AddSpeakers(c.Pieces!); break;
                case GardenDemoAction.Revise: Garden.Revise(c.Pieces!); break;
                case GardenDemoAction.Finish: Garden.Finish(); break;
                // The grass of a ready recording stays whatever happens to the voices; the scene says it in words.
                case GardenDemoAction.Stop when update.Work.Job == "speakers" && client.File is { State: "done" }: break;
                case GardenDemoAction.Stop: Garden.Stop(c.State!, c.Reason); break;
            }
        }
    }

    internal void Draw()
    {
        if (!IsVisible) return;
        var choice = listening.Choice;
        var showVideo = videoButton && listening.HasVideo;
        VideoButton.Visibility = showVideo ? Visibility.Visible : Visibility.Collapsed;
        if (!showVideo) ResetVideoPreview();
        UpdateGardenState();
        Controls.Visibility = Visibility.Visible;
        PlayButton.IsEnabled = choice.Playable;
        SpeedButton.IsEnabled = choice.Playable;
        PlayButton.ToolTip = choice.Message ?? Speech.Text("common.space");
        ToolTipService.SetShowOnDisabled(PlayButton, true);
        DrawWho();
        DrawOverview();
        DrawSeams();
        DrawGarden();
        Garden.UseFrames(listening.HasVideo && !client.Project ? client.Frames : null, client.Folder);
        var playing = listening.Playing;
        PlayText.Text = playing ? Speech.Text("common.pause") : Speech.Text("player.listen");
        Glyph.Playing = playing;
        Glyph.SetResourceReference(PlayGlyph.FillProperty, choice.Playable ? "Accent" : "Muted");
        AutomationProperties.SetName(PlayButton, PlayText.Text);
        var speed = PlayerPlan.SpeedText(listening.Speed);
        SpeedButton.Content = speed;
        AutomationProperties.SetName(SpeedButton, Speech.Text("player.speed-title") + speed);
        TotalText.Text = CallTime.Format(listening.Length);
        Place();
    }

    /// <summary>How a command of the window «Кто говорит» runs: its failure is shown by the recording. Null: no such button.</summary>
    internal Action<Func<Task>>? Run { get; set; }
    private SpeakersWindow? people;
    internal SpeakersWindow? People => people;
    private TextWindow? textWindow;
    internal TextWindow? Words => textWindow;
    /// <summary>The window scrolls its conversation to this reply.</summary>
    internal Action<FeedRow>? ShowRow { get; set; }
    /// <summary>The name of the shown recording, for a file with its text.</summary>
    internal Func<string>? RecordTitle { get; set; }

    private readonly WorkEta eta = new();
    private string? etaCall;

    private void Estimate(WorkJob work)
    {
        if (etaCall != work.Call) { etaCall = work.Call; eta.Reset(); }
        eta.Add(work.Job, work.State, work.AtS, work.DurationS, System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
    }

    /// <summary>How much of a new file is counted and written down: a daisy in the button of the one who does it.</summary>
    private void DrawNewFile()
    {
        var fresh = !client.Project && client.File is { State: not "done" };
        WorkJob? Work(string job) => client.Id is { } id ? client.Works.GetValueOrDefault((id, job)) : null;
        var loud = Work("loudness");
        Glyph.Share = fresh && loud is { State: "working" or "done" } ? WorkStageText.Share(loud) : null;
        var text = Work("text");
        TextSign.Share = text is { State: "working" } ? WorkStageText.Share(text) : null;
        TextText.Text = text is { State: "working" } ? $"{Math.Round(WorkStageText.Share(text) * 100)} %" : WorkStageText.Pending(text) ? Speech.Text("common.waiting") : Speech.Text("common.text");
        TextText.Visibility = WhoText.Visibility;
        TextButton.ToolTip = fresh && text != null ? Speech.Text("player.text") + WorkStageText.Status("text", text, false, eta.Left("text")) : Speech.Text("player.text-unclear-places-copy-save");
        AutomationProperties.SetName(TextButton, (string)TextButton.ToolTip);
        textWindow?.Draw();
    }

    // The window was opened in the middle of the work: the heroes catch up with what is done.
    private void Replay()
    {
        if (gardenLive || client.Project || client.Id is not { } id || client.File is not { State: not "done" }) return;
        foreach (var job in new[] { "loudness", "text", "speakers" })
        {
            if (!client.Works.TryGetValue((id, job), out var work) || !WorkStageText.Pending(work) && (job != "loudness" || gardenPeaks != null)) continue;
            var ready = job == "loudness" && work is { AtS: { } at, DurationS: > 0 } ? (int)Math.Clamp(at / work.DurationS.Value * work.Loudness.Length, 0, work.Loudness.Length) : 0;
            ApplyWork(new(work, ready > 0 ? 0 : null, [.. work.Loudness.Take(ready)], [], work.Speakers));
        }
    }

    private void DrawWho()
    {
        if (client == null) return;
        var here = Run != null && !client.Project && client.Id != null && client.Phase == Phase.Done;
        WhoButton.Visibility = TextButton.Visibility = here ? Visibility.Visible : Visibility.Collapsed;
        // Signs stay, words go first when there is no room.
        var room = Controls.ActualWidth;
        PlayText.Visibility = !here || room >= 430 ? Visibility.Visible : Visibility.Collapsed;
        WhoText.Visibility = room >= 510 ? Visibility.Visible : Visibility.Collapsed;
        DrawNewFile();
        if (!here) { people?.Close(); textWindow?.Close(); return; }
        var progress = SpeakersPlan.Progress(client);
        // In the queue nobody works yet: the two still stand there.
        WhoSign.Progress = SpeakersPlan.Waits(client) ? null : progress;
        WhoText.Text = SpeakersPlan.Waits(client) ? Speech.Text("common.waiting") : progress is { } share ? $"{Math.Round(share * 100)} %" : Speech.Text("common.who-speaks");
        var name = progress != null ? Speech.Text("player.working-out-who-speaks-show")
            : SpeakersPlan.Starts(client) ? Speech.Text("common.work-out-who-speaks") : Speech.Text("player.who-speaks-the-speakers");
        WhoButton.ToolTip = name;
        AutomationProperties.SetName(WhoButton, name);
        people?.Draw();
    }

    // The first click starts the work, later ones only open and close the window: nothing starts by accident.
    private void ShowWho(object sender, RoutedEventArgs e)
    {
        if (people != null) { people.Close(); return; }
        if (Run == null || client.Id is not { } id) return;
        if (SpeakersPlan.Starts(client)) { Run(() => client.FindSpeakersAsync(id)); return; }
        if (Window.GetWindow(this) is not { } owner) return;
        textWindow?.Close(); // Both stand at the same place.
        people = new SpeakersWindow(client, listening, Run);
        people.Closed += (_, _) => people = null;
        BesideWindow.Open(people, owner);
    }

    // Only opens and closes the window: nothing is recognized again by accident.
    private void ShowText(object sender, RoutedEventArgs e)
    {
        if (textWindow != null) { textWindow.Close(); return; }
        if (Run == null || client.Id == null || Window.GetWindow(this) is not { } owner) return;
        people?.Close();
        textWindow = new TextWindow(client, listening, Run, row => ShowRow?.Invoke(row), RecordTitle?.Invoke() ?? "");
        textWindow.Closed += (_, _) => textWindow = null;
        BesideWindow.Open(textWindow, owner);
    }

    private void DrawSeams()
    {
        Seams.Children.Clear();
        if (client == null || !client.Project || listening.Length <= 0) return;
        foreach (var item in client.Items.Skip(1))
        {
            var line = new System.Windows.Shapes.Rectangle { Width = 2, Height = 22 };
            line.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted");
            Canvas.SetLeft(line, 13 + Math.Max(0, Seams.ActualWidth - 26) * (Garden.FishActive ? Garden.ScaleFraction(item.StartS) : item.StartS / listening.Length));
            Canvas.SetTop(line, 11);
            Seams.Children.Add(line);
        }
    }

    private void DrawGarden()
    {
        if (gardenCall != client.Id || gardenPeaks != null && !PlayerPlan.PlaysUnroll(client.Loudness))
        {
            gardenCall = client.Id;
            gardenPeaks = null;
            demoGardenCursor = 0;
            gardenLive = gardenFeedReady = false;
            Glyph.ResetHome();
            WhoSign.ResetHome();
            Garden.ResetForPlayer();
            if (client.NoSpeech is { } reason && GardenDemoPlayback.Current?.Contains(client.Id) != true) Garden.ShowNoSpeech(reason);
        }
        if (GardenDemoPlayback.Current is { } demo && client.Id is { } id && demo.Contains(id))
        {
            demoGardenCursor = demo.Draw(Garden, id, demoGardenCursor);
            return;
        }
        // The live scene owns the garden; edits to the finished feed revise its signs.
        if (gardenLive)
        {
            var current = PlayerPlan.GardenSpeakers(client.Feed, listening.Length);
            if (client.Phase == Phase.Done && gardenFeedReady && !gardenSpeakers.SequenceEqual(current))
                Garden.ReviseReady(current);
            gardenFeedReady = client.Phase == Phase.Done;
            gardenSpeakers = current;
            if (gardenFeedReady)
            {
                var rows = client.Feed.ToArray();
                Garden.ReadyVoice = PlayerPlan.VoiceOf(rows);
            }
            if (client.NoSpeech is { } liveReason) Garden.ShowNoSpeech(liveReason);
            return;
        }
        if (client.Loudness is not { Count: > 0 } peaks) { Replay(); return; }
        var speakers = PlayerPlan.GardenSpeakers(client.Feed, listening.Length);
        if (ReferenceEquals(gardenPeaks, peaks) && gardenLength == listening.Length && gardenSpeakers.SequenceEqual(speakers)) return;
        bool revise = ReferenceEquals(gardenPeaks, peaks) && gardenLength == listening.Length;
        gardenPeaks = peaks;
        gardenLength = listening.Length;
        gardenSpeakers = speakers;
        var feed = client.Feed.ToArray();
        if (revise) Garden.ReviseReady(speakers);
        else Garden.ShowReady(peaks.Count == GardenData.Count ? peaks : Enumerable.Range(0, GardenData.Count)
            .Select(i => peaks[(int)((i + .5) / GardenData.Count * peaks.Count)]).ToArray(), speakers, gardenLength);
        Garden.ReadyVoice = PlayerPlan.VoiceOf(feed);
        // ShowReady clears the status; no speech stays said.
        if (client.NoSpeech is { } noSpeech) Garden.ShowNoSpeech(noSpeech);
        if (!revise) Replay();
    }

    private void ToggleSpeakers(object sender, RoutedEventArgs e)
    {
        if (GardenView != null) Garden.ShowSpeakers = SpeakersCheck.IsChecked == true;
    }

    private void UpdateGardenState()
    {
        var left = client?.File is { State: not "done" } && etaCall == client.Id ? eta.Total() : null;
        Silence.Text = Garden.Status.Length > 0 ? Garden.Status : listening?.Choice.Message
            ?? (left > 0 ? Speech.Text("player.left") + FileText.Left(left) : "");
        UpdateKnob();
    }

    private void UpdateKnob()
    {
        if (Knob is not { } knob) return;
        knob.Opacity = Garden.Waiting && Seek.Value == 0 ? 0 : 1;
        // The slider keeps half a knob at its ends, the grass has its own margins: the tip stands where the grass is mown.
        double shift = Garden.Measured ? 13 + Math.Max(0, Seek.ActualWidth - 26) * Garden.ScaleFraction(Seek.Value)
            - (8 + Math.Max(0, Seek.ActualWidth - 16) * Seek.Value / Seek.Maximum) : 0;
        if (knob.RenderTransform is not System.Windows.Media.TranslateTransform place || place.X != shift)
            knob.RenderTransform = new System.Windows.Media.TranslateTransform(shift, 0);
    }

    private void Place()
    {
        if (!IsVisible) return;
        var position = listening.Position;
        Garden.PlaybackTime = dragging ? Seek.Value : position;
        if (Overview.IsVisible && !dragging) Overview.Position = position;
        Garden.Rustle();
        Garden.RefreshZoomPosition();
        if (client.Project && ProjectTimeline.At(client.Items, position) is { } item)
        {
            Seek.ToolTip = $"{item.Index + 1}. {Shelf.Title(item)} · {CallTime.Format(position - item.StartS)}" +
                (listening.Choice.Message is { } why ? $". {why}" : "");
        }
        NowText.Text = CallTime.Format(dragging ? Seek.Value : position);
        if (!dragging)
        {
            placing = true;
            Seek.Maximum = Math.Max(1, listening.Length);
            Seek.Value = position;
            placing = false;
        }
        UpdateKnob();
        UpdateVideoPreview(dragging ? Seek.Value : position);
        Garden.RefreshKeyboardFrame();
        AutomationProperties.SetItemStatus(Seek, CallTime.Format(position));
        var now = PlayerPlan.Voice(client.Feed, position);
        if (now != voice)
        {
            voice = now;
            // The knob is the tail of the sign, in the color of the one who speaks.
            Knob?.SetResourceReference(BackgroundProperty, now == null ? "Accent" : SpeakerBrush.Key(now));
        }
    }

    private Thumb? Knob => Seek.Template?.FindName("Knob", Seek) as Thumb;

    /// <summary>Where the knob stands and its color: the tail of the unroll lands there.</summary>
    internal (double X, System.Windows.Media.Color Fill)? KnobAt(UIElement layer) =>
        Knob is { IsVisible: true, ActualWidth: > 0 } knob && knob.Background is System.Windows.Media.SolidColorBrush brush
            ? (knob.TranslatePoint(new Point(knob.ActualWidth / 2, 0), layer).X, brush.Color) : null;

    private void OpenVideo(object sender, RoutedEventArgs e) => listening.OpenVideo(() => DesktopFlight.ScreenBounds(VideoButton));

    private void Toggle(object sender, RoutedEventArgs e) => TogglePlayback();

    internal void TogglePlayback()
    {
        Glyph.ClaimButton();
        listening.Toggle();
        Glyph.Playing = listening.Playing;
    }

    private void ChangeSpeed(object sender, RoutedEventArgs e) => listening.NextSpeed();

    private void Moved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (placing) return;
        if (dragging)
        {
            NowText.Text = CallTime.Format(e.NewValue);
            UpdateVideoPreview(e.NewValue);
        }
        else listening.Go(e.NewValue);
    }

    private void ResetVideoPreview()
    {
        previewSerial++;
        previewKey = null;
        previewShownKey = null;
        VideoImage.Source = null;
        VideoPreview.Visibility = Visibility.Collapsed;
        VideoText.Visibility = Visibility.Visible;
    }

    internal string FramePreviewState => VideoPreview.Visibility == Visibility.Visible ? "кадр"
        : VideoButton.Visibility == Visibility.Visible ? "надпись" : "скрыто";

    internal bool FramePreviewReadyAt(double time)
    {
        if (client == null || previewShownKey == null || VideoPreview.Visibility != Visibility.Visible) return false;
        var frame = FramePlan.Nearest(client.Project ? null : client.Frames, time);
        return frame != null && previewShownKey == (client.Folder ?? "") + "\n" + frame.File;
    }

    private void UpdateVideoPreview(double time)
    {
        if (client == null || listening == null || VideoButton.Visibility != Visibility.Visible) return;
        var folder = client.Folder;
        var frame = FramePlan.Nearest(client.Project ? null : client.Frames, time);
        if (frame == null || string.IsNullOrWhiteSpace(folder))
        {
            if (previewKey == null) return;
            previewSerial++;
            previewKey = null;
            previewShownKey = null;
            VideoImage.Source = null;
            VideoPreview.Visibility = Visibility.Collapsed;
            VideoText.Visibility = Visibility.Visible;
            return;
        }
        var key = folder + "\n" + frame.File;
        if (key == previewKey) return;
        previewKey = key;
        var serial = ++previewSerial;
        _ = LoadPreviewAsync(serial, key, folder, frame);
    }

    private async Task LoadPreviewAsync(int serial, string key, string folder, RecordingFrame frame)
    {
        ImageSource? picture;
        try { picture = await FrameCache.Shared.Load(folder, frame); }
        catch (Exception error) when (error is not OutOfMemoryException) { picture = null; }
        if (serial != previewSerial) return;
        if (picture == null)
        {
            previewShownKey = null;
            VideoImage.Source = null;
            VideoPreview.Visibility = Visibility.Collapsed;
            VideoText.Visibility = Visibility.Visible;
            return;
        }
        previewShownKey = key;
        VideoImage.Source = picture;
        VideoPreview.Visibility = Visibility.Visible;
        VideoText.Visibility = Visibility.Collapsed;
    }
}
