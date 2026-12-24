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

    public PreparationPage() => InitializeComponent();

    public void Use(Preparation value)
    {
        preparation = value;
        preparation.Changed += Draw;
        Draw();
    }

    internal static string Size(long bytes) =>
        bytes < 1_000_000_000 ? Speech.Of($"{bytes / 1_000_000} МБ", $"{bytes / 1_000_000} MB") : Speech.Of($"{bytes / 1e9:0.0} ГБ", $"{bytes / 1e9:0.0} GB");

    private void Draw()
    {
        var (busy, step) = (preparation!.Busy, preparation.Step);
        TitleText.Text = preparation.Stopping ? Speech.Of("Приостанавливаем скачивание", "Pausing the download")
            : !busy ? downloading && preparation.Error == null ? Speech.Of("Скачивание на паузе", "The download is paused") : Speech.Of("Осталось скачать модели", "The models are still to be downloaded") : step switch
        {
            "compress" => Speech.Of("Сжимаем модель", "Compressing the model"),
            "check" => Speech.Of("Проверяем", "Checking"),
            _ => Speech.Of("Скачиваем модели", "Downloading the models"),
        };
        DetailText.Text = !busy ? downloading ? Speech.Of("Скачивание можно продолжить с того же места.", "The download can go on from the same place.")
            : Speech.Of($"Это {Size(preparation.Size)}, один раз. Потом Ромашка работает без интернета, а на диске останется меньше гигабайта.", $"It is {Size(preparation.Size)}, once. After that Busy Daisy works without the internet and takes less than a gigabyte on the disk.")
            : step switch
            {
                "compress" => Speech.Of("Займёт несколько минут. Компьютер может шуметь, это нормально.", "It takes a few minutes. The computer may get noisy, that is normal."),
                "check" => Speech.Of("Первый запуск на новом компьютере бывает долгим.", "The first start on a new computer may take long."),
                "download" => preparation.Total > 0
                    ? Speech.Of($"{Math.Floor(100.0 * preparation.Done / preparation.Total)} % · {Size(preparation.Done)} из {Size(preparation.Total)}.", $"{Math.Floor(100.0 * preparation.Done / preparation.Total)}% · {Size(preparation.Done)} of {Size(preparation.Total)}.")
                    : Speech.Of($"Скачано {Size(preparation.Done)}.", $"Downloaded {Size(preparation.Done)}."),
                _ => Speech.Of("Смотрим, что уже есть.", "Looking at what is already here."),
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
        MainButton.Content = downloading ? Speech.Of("Продолжить", "Resume") : preparation.Error != null ? Speech.Of("Попробовать ещё раз", "Try again") : Speech.Of("Скачать", "Download");
        MainButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        PauseButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.IsEnabled = !preparation.Stopping;
    }

    private async void Press(object sender, RoutedEventArgs e)
    {
        if (preparation!.Busy)
        {
            state = DownloadState.Paused;
            if (downloading) Ring.Set(share, state);
            preparation.Stop();
        }
        else await preparation.RunAsync();
    }

    private async Task ShowWorkAsync()
    {
        await Ring.Settled;
        if (state != DownloadState.Done) return;
        downloading = false;
        Draw();
    }
}
