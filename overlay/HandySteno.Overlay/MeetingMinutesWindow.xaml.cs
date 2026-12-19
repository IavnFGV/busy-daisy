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

    internal MeetingMinutesWindow(CallClient client, Listening sound, Action<Func<Task>> run,
        Action<MinuteItem> chosen, Action<Button> settings, Action dismissed)
    {
        InitializeComponent();
        this.client = client;
        this.dismissed = dismissed;
        List.Use(client, run, sound);
        List.HighlightNew = true;
        List.Chosen += chosen;
        Status.Use(client, run);
        Status.Connect += settings;
        new WindowInteropHelper(this).EnsureHandle();
    }

    internal void Open()
    {
        dismissing = false;
        FinishMotion();
        Draw();
        Show();
        if (RayMotion.Current.Allows(RayRole.Morph))
        {
            var scale = new ScaleTransform();
            Card.RenderTransform = scale;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        }
    }

    internal void FaceCall(bool left) => Card.RenderTransformOrigin = new Point(left ? 1 : 0, 0.5);

    internal void Draw()
    {
        List.Draw();
        Status.Draw();
        Where.Text = client.Minutes is { On: true } status
            ? client.MinutesModels.FirstOrDefault(model => model.Id == status.Provider)?.Name ?? status.Provider ?? ""
            : "Протокол остановлен";
        Announce.Changed(Where, Where.Text, ref whereTold);
        CopyButton.IsEnabled = client.MinuteItems.Count > 0;
    }

    internal void FinishMotion()
    {
        Card.RenderTransform = Transform.Identity;
        if (dismissing) HideAfterMotion();
    }

    private void HideAfterMotion()
    {
        dismissing = false;
        Hide();
        dismissed();
    }

    private void Copy(object sender, RoutedEventArgs e) =>
        MinutesWindow.Copy(MinutesText.Copy(client.MinuteItems), CopyButton, "Скопировать");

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
        var scale = new ScaleTransform();
        Card.RenderTransform = scale;
        var animation = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
        animation.Completed += (_, _) => { if (dismissing && !closing) HideAfterMotion(); };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
    }

    internal void CloseForGood()
    {
        closing = true;
        Close();
    }
}
