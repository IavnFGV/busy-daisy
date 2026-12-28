using System.Windows;
using System.Windows.Controls;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Shown instead of the start screen until the models are on this computer.</summary>
public partial class PreparationPage : UserControl
{
    private Preparation? preparation;
    private bool downloading;
    private DownloadState state = DownloadState.Paused;
    private double? share;
    private string offer = "setup.download";

    public PreparationPage() => InitializeComponent();

    public void Use(Preparation value)
    {
        preparation = value;
        preparation.Changed += Draw;
        Draw();
    }

    internal static string Size(long bytes) =>
        bytes < 1_000_000_000 ? Speech.Text("common.mb", bytes / 1_000_000) : Speech.Text("setup.gb", $"{bytes / 1e9:0.0}");

    private void Draw()
    {
        var (busy, step) = (preparation!.Busy, preparation.Step);
        TitleText.Text = preparation.Stopping ? Speech.Text("setup.pausing-the-download")
            : !busy ? downloading && preparation.Error == null ? Speech.Text("setup.the-download-is-paused") : Speech.Text("setup.the-models-are-still") : step switch
        {
            "compress" => Speech.Text("setup.compressing-the-model"),
            "check" => Speech.Text("setup.checking"),
            _ => Speech.Text("setup.downloading-the-models"),
        };
        DetailText.Text = !busy ? downloading ? Speech.Text("setup.the-download-can-go")
            : Speech.Text("setup.it-is-once-after", Size(preparation.Size))
            : step switch
            {
                "compress" => Speech.Text("setup.it-takes-a-few-minutes"),
                "check" => Speech.Text("setup.the-first-start"),
                "download" => preparation.Total > 0
                    ? Speech.Text("setup.of", Math.Floor(100.0 * preparation.Done / preparation.Total), Size(preparation.Done), Size(preparation.Total))
                    : Speech.Text("setup.downloaded", Size(preparation.Done)),
                _ => Speech.Text("setup.looking-at-what-is-already"),
            };
        ProblemText.Text = preparation.Error ?? "";
        ProblemText.Visibility = preparation.Error != null ? Visibility.Visible : Visibility.Collapsed;
        if (busy && step == "download")
        {
            if (!downloading) Ring.Begin();
            downloading = true;
            share = preparation.Total > 0 ? (double)preparation.Done / preparation.Total : null;
            state = preparation.Stopping ? DownloadState.Paused
                : preparation.Error != null ? DownloadState.Interrupted : DownloadState.Running;
        }
        else if (downloading)
        {
            state = preparation.Error != null ? DownloadState.Interrupted
                : busy && step is "compress" or "check" || preparation.Ready ? DownloadState.Done : DownloadState.Paused;
        }
        WorkRing.Share = 1;
        WorkRing.Endless = busy;
        Ring.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        WorkRing.Visibility = downloading ? Visibility.Collapsed : Visibility.Visible;
        if (downloading)
        {
            var wasDone = Ring.Settled;
            Ring.Set(share, state);
            if (busy && step != "download" && state == DownloadState.Done && (wasDone != Ring.Settled || Ring.Settled.IsCompleted))
                _ = ShowWorkAsync();
        }
        if (!busy) offer = downloading ? "common.resume" : preparation.Error != null ? "setup.try-again" : "setup.download"; // The pressed button keeps its words.
        MainButton.Content = Speech.Text(offer);
        MainButton.IsEnabled = !busy;
        PauseButton.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        PauseButton.IsEnabled = !preparation.Stopping;
    }

    private async void Begin(object sender, RoutedEventArgs e)
    {
        if (!preparation!.Busy) await preparation.RunAsync();
    }

    private void Pause(object sender, RoutedEventArgs e)
    {
        if (!preparation!.Busy) return;
        state = DownloadState.Paused;
        if (downloading) Ring.Set(share, state);
        preparation.Stop();
    }

    private async Task ShowWorkAsync()
    {
        await Ring.Settled;
        if (state != DownloadState.Done) return;
        downloading = false;
        Draw();
    }
}
