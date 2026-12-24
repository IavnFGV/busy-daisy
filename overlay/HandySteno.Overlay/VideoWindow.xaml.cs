using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

public partial class VideoWindow : Window
{
    private readonly App app = (App)Application.Current;
    private readonly CallClient client;
    private readonly Listening listening;
    private bool ending;

    internal VideoWindow(CallClient client, Listening listening)
    {
        (this.client, this.listening) = (client, listening);
        InitializeComponent();
        WindowFrame.Follow(this);
        Player.Use(listening, client, showVideo: false);
        listening.Changed += Draw;
        client.PropertyChanged += ClientChanged;
        this.FollowLanguage(Draw);
        StateChanged += (_, _) => Frame.Margin = WindowState == WindowState.Maximized ? Native.HiddenEdge(this) : default;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (app.Options.VideoWindow is { } place)
        {
            (Width, Height) = (Math.Max(MinWidth, place.Width), Math.Max(MinHeight, place.Height));
            if (Native.Reachable(new Rect(place.Left, place.Top, Width, 52)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                (Left, Top) = (place.Left, place.Top);
            }
            if (place.Maximized) WindowState = WindowState.Maximized;
        }
    }

    private void ClientChanged(object? sender, PropertyChangedEventArgs e) => app.Guard(() =>
    {
        listening.Follow();
        if (IsVisible) listening.PrepareVideo();
        Draw();
    });

    private Func<Rect?>? button;
    private bool leaving;

    internal async void Open(Func<Rect?>? from = null)
    {
        if (from != null) button = from;
        var fly = !IsVisible && from != null;
        void Appear()
        {
            listening.Follow();
            Show();
            listening.PrepareVideo();
            Draw();
            if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
            Activate();
        }
        if (fly) await DesktopFlight.Arrive(this, NameText, from!(), open: Appear);
        else Appear();
    }

    private void Draw()
    {
        if (!IsVisible) return;
        NameText.Text = client.Title ?? client.File?.Source?.Name ?? client.Id ?? Speech.Text("common.video");
        Title = NameText.Text + Speech.Text("video.busy-daisy");
        var media = listening.Media;
        var message = VideoPlan.Message(client.Kind, listening.Recording, !listening.Choice.Playable,
            media.Opened || listening.Blind, media.Player?.HasVideo == true);
        Message.Text = message ?? "";
        Message.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        Picture.Source = message == null && media.Player is { } player
            ? new DrawingImage(new VideoDrawing { Player = player, Rect = new Rect(0, 0, player.NaturalVideoWidth, player.NaturalVideoHeight) }) : null;
        Player.Visibility = listening.Recording ? Visibility.Collapsed : Visibility.Visible;
        Player.Draw();
    }

    internal void CloseForGood()
    {
        ending = true;
        SavePlace();
        listening.Changed -= Draw;
        client.PropertyChanged -= ClientChanged;
        Close();
    }

    private void SavePlace()
    {
        var place = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (place.IsEmpty || !double.IsFinite(place.Left) || !double.IsFinite(place.Top)) return;
        app.SaveOptions(app.Options with { VideoWindow = new(place.Left, place.Top, place.Width, place.Height, WindowState == WindowState.Maximized) });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (ending) return;
        e.Cancel = true;
        SavePlace();
        if (leaving) return;
        if (WindowState != WindowState.Normal || button?.Invoke() is not { } to) { Hide(); return; }
        leaving = true;
        // Back into the button it came out of; Depart hides at once when animation is off.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            try { await DesktopFlight.Depart(this, NameText, to); }
            finally { leaving = false; }
        });
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void SwitchSize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        if (Keyboard.Modifiers != ModifierKeys.None || Keyboard.FocusedElement is ButtonBase || !listening.Choice.Playable) return;
        if (e.Key == Key.Space) { listening.Toggle(); e.Handled = true; }
        else if (e.Key is Key.Left or Key.Right) { listening.Nudge(e.Key == Key.Left ? -1 : 1); e.Handled = true; }
    }
}
