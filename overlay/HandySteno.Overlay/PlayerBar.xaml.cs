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
        Controls.Visibility = choice.Playable ? Visibility.Visible : Visibility.Collapsed;
        var playing = listening.Playing;
        PlayText.Text = playing ? "Пауза" : "Слушать";
        AutomationProperties.SetName(PlayButton, PlayText.Text);
        var speed = PlayerPlan.SpeedText(listening.Speed);
        SpeedButton.Content = speed;
        AutomationProperties.SetName(SpeedButton, "Скорость " + speed);
        TotalText.Text = CallTime.Format(listening.Length);
        Place();
    }

    private void Place()
    {
        if (!IsVisible) return;
        var position = listening.Position;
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
        }
        // The sign moves only while something sounds.
        if (listening.Playing) Sign.Push(listening.Level);
    }

    private void OpenVideo(object sender, RoutedEventArgs e) => listening.OpenVideo();

    private void Toggle(object sender, RoutedEventArgs e) => listening.Toggle();

    private void ChangeSpeed(object sender, RoutedEventArgs e) => listening.NextSpeed();

    private void Moved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (placing) return;
        if (dragging) NowText.Text = CallTime.Format(e.NewValue);
        else listening.Go(e.NewValue);
    }
}
