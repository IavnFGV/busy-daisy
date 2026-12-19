using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

    public PlayerBar()
    {
        InitializeComponent();
        Seams.SizeChanged += (_, _) => { DrawSeams(); DrawWaveform(); };
        IsVisibleChanged += (_, _) =>
        {
            if (listening != null) Draw();
        };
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
    }

    internal void Draw()
    {
        if (!IsVisible) return;
        var choice = listening.Choice;
        VideoButton.Visibility = videoButton && listening.HasVideo ? Visibility.Visible : Visibility.Collapsed;
        Silence.Text = choice.Message ?? "";
        Silence.Visibility = choice.Playable ? Visibility.Collapsed : Visibility.Visible;
        Controls.Visibility = Visibility.Visible;
        PlayButton.IsEnabled = choice.Playable;
        SpeedButton.IsEnabled = choice.Playable;
        PlayButton.ToolTip = choice.Message ?? "Пробел";
        ToolTipService.SetShowOnDisabled(PlayButton, true);
        DrawSeams();
        DrawWaveform();
        var playing = listening.Playing;
        PlayText.Text = playing ? "Пауза" : "Слушать";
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
            Canvas.SetLeft(line, 13 + Math.Max(0, Seams.ActualWidth - 26) * item.StartS / listening.Length);
            Canvas.SetTop(line, 11);
            Seams.Children.Add(line);
        }
    }

    private void DrawWaveform()
    {
        Waveform.Children.Clear();
        if (client == null || listening.Length <= 0 || Waveform.ActualWidth <= 26) return;
        var width = Waveform.ActualWidth - 26;
        var count = Math.Max(1, (int)(width / 4));
        var peaks = client.Loudness;
        for (var i = 0; i < count; i++)
        {
            var fraction = (i + .5) / count;
            var speaker = PlayerPlan.Voice(client.Feed, fraction * listening.Length);
            var peak = peaks is { Count: > 0 } ? Math.Clamp(peaks[(int)(fraction * peaks.Count)], 0, 1) : 0;
            var height = 3 + peak * 29;
            var bar = new System.Windows.Shapes.Rectangle { Width = 2, Height = height, RadiusX = 1, RadiusY = 1 };
            bar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, speaker == null ? "Muted" : SpeakerBrush.Key(speaker));
            Canvas.SetLeft(bar, 13 + fraction * width - 1);
            Canvas.SetTop(bar, (Waveform.ActualHeight - height) / 2);
            Waveform.Children.Add(bar);
        }
    }

    private void Place()
    {
        if (!IsVisible) return;
        var position = listening.Position;
        if (client.Project && ProjectTimeline.At(client.Items, position) is { } item)
            Seek.ToolTip = $"{item.Index + 1}. {Shelf.Title(item)} · {CallTime.Format(position - item.StartS)}" +
                (listening.Choice.Message is { } why ? $". {why}" : "");
        NowText.Text = CallTime.Format(dragging ? Seek.Value : position);
        if (!dragging)
        {
            placing = true;
            Seek.Maximum = Math.Max(1, listening.Length);
            Seek.Value = position;
            placing = false;
        }
        AutomationProperties.SetItemStatus(Seek, CallTime.Format(position));
        var now = PlayerPlan.Voice(client.Feed, position);
        if (now != voice)
        {
            voice = now;
            Sign.State = new RaySignState { Speakers = now == null ? null : [new(now, 1)] };
            // The knob is the tail of the sign, in the color of the one who speaks.
            Knob?.SetResourceReference(BackgroundProperty, now == null ? "Accent" : SpeakerBrush.Key(now));
        }
        // The sign moves only while something sounds.
        if (listening.Playing) Sign.Push(listening.Level);
    }

    private Thumb? Knob => Seek.Template?.FindName("Knob", Seek) as Thumb;

    /// <summary>Where the knob stands and its color: the tail of the unroll lands there.</summary>
    internal (double X, System.Windows.Media.Color Fill)? KnobAt(UIElement layer) =>
        Knob is { IsVisible: true, ActualWidth: > 0 } knob && knob.Background is System.Windows.Media.SolidColorBrush brush
            ? (knob.TranslatePoint(new Point(knob.ActualWidth / 2, 0), layer).X, brush.Color) : null;

    private void OpenVideo(object sender, RoutedEventArgs e) => listening.OpenVideo(() => DesktopFlight.ScreenBounds(VideoButton));

    private void Toggle(object sender, RoutedEventArgs e) => listening.Toggle();

    private void ChangeSpeed(object sender, RoutedEventArgs e) => listening.NextSpeed();

    private void Moved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (placing) return;
        if (dragging) NowText.Text = CallTime.Format(e.NewValue);
        else listening.Go(e.NewValue);
    }
}
