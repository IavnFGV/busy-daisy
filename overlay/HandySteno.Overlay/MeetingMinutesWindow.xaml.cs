using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using HandySteno.Client;

namespace HandySteno.Overlay;

public partial class MeetingMinutesWindow : Window
{
    private readonly CallClient client;
    private readonly Action dismissed;
    private bool closing;
    private bool dismissing;
    private string? whereTold;
    private bool faceLeft;
    private readonly Func<Rect?> buttonBounds;

    internal MeetingMinutesWindow(CallClient client, Listening sound, Action<Func<Task>> run,
        Action<MinuteItem> chosen, Action<Button> settings, Action dismissed, Func<Rect?> buttonBounds)
    {
        InitializeComponent();
        this.client = client;
        this.dismissed = dismissed;
        this.buttonBounds = buttonBounds;
        List.Use(client, run, sound);
        List.HighlightNew = true;
        List.Chosen += chosen;
        Status.Use(client, run);
        Status.Connect += settings;
        new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>With <paramref name="from"/> the window grows out of that screen rect, else out of the call window's side.</summary>
    internal void Open(Rect? from = null)
    {
        dismissing = false;
        FinishMotion();
        Draw();
        Show();
        if (!RayMotion.Current.Allows(RayRole.Morph)) return;
        if (Morph(from) is { } start)
        {
            Play(start, CardMorph.Whole, null);
            return;
        }
        var scale = new ScaleTransform();
        Card.RenderTransform = scale;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromSeconds(MotionTimings.Seconds("side-open"))));
    }

    // The screen rect as a card shape; null when there is no such rect or no layout yet.
    private CardMorph? Morph(Rect? screen)
    {
        if (screen is not { } rect || !IsVisible || PresentationSource.FromVisual(Card) == null) return null;
        UpdateLayout();
        Card.RenderTransform = Transform.Identity;
        var top = Card.PointFromScreen(rect.TopLeft);
        var bottom = Card.PointFromScreen(rect.BottomRight);
        var shape = CardMorph.Into(top.X, top.Y, bottom.X - top.X, bottom.Y - top.Y, Card.ActualWidth, Card.ActualHeight);
        return shape == CardMorph.Whole ? null : shape;
    }

    private void Play(CardMorph from, CardMorph to, EventHandler? done)
    {
        Card.RenderTransformOrigin = new Point(0, 0);
        var scale = new ScaleTransform(from.ScaleX, from.ScaleY);
        var move = new TranslateTransform(from.X, from.Y);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(move);
        Card.RenderTransform = group;
        var length = TimeSpan.FromSeconds(Timings.Get("card").Seconds);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        DoubleAnimation Step(double a, double b) => new(a, b, length) { EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Step(from.ScaleX, to.ScaleX));
        move.BeginAnimation(TranslateTransform.XProperty, Step(from.X, to.X));
        move.BeginAnimation(TranslateTransform.YProperty, Step(from.Y, to.Y));
        var last = Step(from.ScaleY, to.ScaleY);
        if (done != null) last.Completed += done;
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, last);
    }

    internal void FaceCall(bool left)
    {
        faceLeft = left;
        if (!dismissing && Card.RenderTransform == Transform.Identity) Card.RenderTransformOrigin = SideOrigin;
    }

    private Point SideOrigin => new(faceLeft ? 1 : 0, 0.5);

    internal void Draw()
    {
        List.Draw();
        Status.Draw();
        Where.Text = client.Minutes is { On: true } status
            ? client.MinutesModels.FirstOrDefault(model => model.Id == status.Provider)?.Name ?? status.Provider ?? ""
            : Speech.Of("Протокол остановлен", "The minutes have stopped");
        Announce.Changed(Where, Where.Text, ref whereTold);
        CopyButton.IsEnabled = client.MinuteItems.Count > 0;
    }

    internal void FinishMotion()
    {
        Card.RenderTransform = Transform.Identity;
        Card.RenderTransformOrigin = SideOrigin;
        if (dismissing) HideAfterMotion();
    }

    private void HideAfterMotion()
    {
        dismissing = false;
        Hide();
        dismissed();
    }

    private void Copy(object sender, RoutedEventArgs e) =>
        MinutesWindow.Copy(MinutesText.Copy(client.MinuteItems, List.ByFlow), CopyButton, Speech.Of("Скопировать", "Copy"));

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (closing) return;
        e.Cancel = true;
        if (dismissing) return;
        List.CloseEditor();
        Status.CloseMenu();
        if (!RayMotion.Current.Allows(RayRole.Morph))
        {
            HideAfterMotion();
            return;
        }
        dismissing = true;
        // The button shows up in the call window first, so there is a place to fly to.
        if (Morph(buttonBounds()) is { } end)
        {
            Play(CardMorph.Whole, end, (_, _) => { if (dismissing && !closing) HideAfterMotion(); });
            return;
        }
        Card.RenderTransformOrigin = SideOrigin;
        var scale = new ScaleTransform();
        Card.RenderTransform = scale;
        var animation = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(MotionTimings.Seconds("side-close")));
        animation.Completed += (_, _) => { if (dismissing && !closing) HideAfterMotion(); };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
    }

    internal void CloseForGood()
    {
        closing = true;
        Close();
    }
}
