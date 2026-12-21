using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
    private bool gardenLive, workSubscribed;
    // The seek bar covers the garden: it shows the sign's words itself and keeps its own between.
    private object? seekTip;
    private string? signTip;

    public GardenStrip Garden => GardenView;

    public PlayerBar()
    {
        InitializeComponent();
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
        ZoomHintText.Text = Garden.ZoomHint;
        ZoomHintSpace.Text = GardenStrip.FrozenZoomHint;
        Garden.Home = () => Glyph.IsVisible && Glyph.ActualWidth > 0
            ? Glyph.TranslatePoint(new Point(Glyph.ActualWidth / 2, Glyph.ActualHeight / 2), Garden) : null;
        Garden.LeftHome += Glyph.LeaveHome;
        Garden.CameHome += Glyph.ArriveHome;
        Garden.HomeChanged += Glyph.ShowHome;
        Garden.PlayerChanged += UpdateGardenState;
        Seek.Loaded += (_, _) => UpdateKnob();
        Seams.SizeChanged += (_, _) => DrawSeams();
        Seek.PreviewMouseRightButtonDown += ForwardGardenRight;
        Seek.PreviewMouseRightButtonUp += ForwardGardenRight;
        seekTip = Seek.ToolTip;
        Seek.MouseMove += (_, e) => ShowSignTip(Garden.LabelAt(e.GetPosition(Garden)));
        Seek.MouseLeave += (_, _) => ShowSignTip(null);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && GardenDemoPlayback.Current?.Contains(gardenCall) == true) gardenCall = null;
            if (listening != null) Draw();
        };
        Loaded += (_, _) => SubscribeWork(true);
        Unloaded += (_, _) => SubscribeWork(false);
        Seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => dragging = true));
        Seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            dragging = false;
            listening.Go(Seek.Value);
        }));
    }

    internal void Use(Listening value, CallClient call, bool showVideo = true)
    {
        (listening, client) = (value, call);
        videoButton = showVideo;
        listening.Changed += Draw;
        listening.Moved += Place;
        if (IsLoaded) SubscribeWork(true);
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
                case GardenDemoAction.Stop: Garden.Stop(c.State!, c.Reason); break;
            }
        }
    }

    internal void Draw()
    {
        if (!IsVisible) return;
        var choice = listening.Choice;
        VideoButton.Visibility = videoButton && listening.HasVideo ? Visibility.Visible : Visibility.Collapsed;
        UpdateGardenState();
        Controls.Visibility = Visibility.Visible;
        PlayButton.IsEnabled = choice.Playable;
        SpeedButton.IsEnabled = choice.Playable;
        PlayButton.ToolTip = choice.Message ?? "Пробел";
        ToolTipService.SetShowOnDisabled(PlayButton, true);
        DrawSeams();
        DrawGarden();
        var playing = listening.Playing;
        PlayText.Text = playing ? "Пауза" : "Слушать";
        Glyph.Playing = playing;
        Glyph.SetResourceReference(PlayGlyph.FillProperty, choice.Playable ? "Accent" : "Muted");
        AutomationProperties.SetName(PlayButton, PlayText.Text);
        var speed = PlayerPlan.SpeedText(listening.Speed);
        SpeedButton.Content = speed;
        AutomationProperties.SetName(SpeedButton, "Скорость " + speed);
        TotalText.Text = CallTime.Format(listening.Length);
        Place();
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
            gardenLive = false;
            Glyph.ResetHome();
            Garden.ResetForPlayer();
            if (client.NoSpeech is { } reason && GardenDemoPlayback.Current?.Contains(client.Id) != true) Garden.ShowNoSpeech(reason);
        }
        if (GardenDemoPlayback.Current is { } demo && client.Id is { } id && demo.Contains(id))
        {
            demoGardenCursor = demo.Draw(Garden, id, demoGardenCursor);
            return;
        }
        // The live scene owns the garden until the call is opened again.
        if (gardenLive)
        {
            if (client.NoSpeech is { } liveReason) Garden.ShowNoSpeech(liveReason);
            return;
        }
        if (client.Loudness is not { Count: > 0 } peaks) return;
        var speakers = PlayerPlan.GardenSpeakers(client.Feed, listening.Length);
        if (ReferenceEquals(gardenPeaks, peaks) && gardenLength == listening.Length && gardenSpeakers.SequenceEqual(speakers)) return;
        gardenPeaks = peaks;
        gardenLength = listening.Length;
        gardenSpeakers = speakers;
        var feed = client.Feed.ToArray();
        Garden.ShowReady(peaks.Count == GardenData.Count ? peaks : Enumerable.Range(0, GardenData.Count)
            .Select(i => peaks[(int)((i + .5) / GardenData.Count * peaks.Count)]).ToArray(), speakers, gardenLength);
        Garden.ReadyVoice = position => PlayerPlan.Voice(feed, position);
        // ShowReady clears the status; no speech stays said.
        if (client.NoSpeech is { } noSpeech) Garden.ShowNoSpeech(noSpeech);
    }

    private void ToggleSpeakers(object sender, RoutedEventArgs e)
    {
        if (GardenView != null) Garden.ShowSpeakers = SpeakersCheck.IsChecked == true;
    }

    private void ForwardGardenRight(object sender, MouseButtonEventArgs e)
    {
        var routed = new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, e.ChangedButton)
        {
            RoutedEvent = e.RoutedEvent == PreviewMouseRightButtonDownEvent ? MouseRightButtonDownEvent : MouseRightButtonUpEvent,
            Source = Garden
        };
        Garden.RaiseEvent(routed);
        e.Handled = routed.Handled;
    }

    private void UpdateGardenState()
    {
        Silence.Text = Garden.Status.Length > 0 ? Garden.Status : listening?.Choice.Message ?? "";
        UpdateKnob();
    }

    private void UpdateKnob()
    {
        if (Knob is not { } knob) return;
        knob.Opacity = Garden.Waiting && Seek.Value == 0 ? 0 : 1;
        double shift = Garden.FishActive ? 13 + Math.Max(0, Seek.ActualWidth - 26) * Garden.ScaleFraction(Seek.Value)
            - (8 + Math.Max(0, Seek.ActualWidth - 16) * Seek.Value / Seek.Maximum) : 0;
        knob.RenderTransform = new System.Windows.Media.TranslateTransform(shift, 0);
        foreach (var name in new[] { "PlayedTrack", "RemainingTrack" })
            if (Seek.Template.FindName(name, Seek) is RepeatButton track) track.Opacity = Garden.FishActive ? 0 : 1;
    }

    private void ShowSignTip(string? label)
    {
        if (label == signTip) return;
        signTip = label;
        Seek.ToolTip = label ?? seekTip;
    }

    private void Place()
    {
        if (!IsVisible) return;
        var position = listening.Position;
        Garden.PlaybackTime = dragging ? Seek.Value : position;
        Garden.RefreshZoomPosition();
        if (client.Project && ProjectTimeline.At(client.Items, position) is { } item)
        {
            seekTip = $"{item.Index + 1}. {Shelf.Title(item)} · {CallTime.Format(position - item.StartS)}" +
                (listening.Choice.Message is { } why ? $". {why}" : "");
            if (signTip == null) Seek.ToolTip = seekTip;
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
        if (dragging) NowText.Text = CallTime.Format(e.NewValue);
        else listening.Go(e.NewValue);
    }
}
