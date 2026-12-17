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
        bytes < 1_000_000_000 ? $"{bytes / 1_000_000} МБ" : $"{bytes / 1e9:0.0} ГБ";

    private void Draw()
    {
        var (busy, step) = (preparation!.Busy, preparation.Step);
        TitleText.Text = preparation.Stopping ? "Приостанавливаем скачивание"
            : !busy ? downloading && preparation.Error == null ? "Скачивание на паузе" : "Осталось скачать модели" : step switch
        {
            "compress" => "Сжимаем модель",
            "check" => "Проверяем",
            _ => "Скачиваем модели",
        };
        DetailText.Text = !busy ? downloading ? "Скачивание можно продолжить с того же места."
            : $"Это {Size(preparation.Size)}, один раз. Потом Стенограф работает без интернета, а на диске останется меньше гигабайта."
            : step switch
            {
                "compress" => "Займёт несколько минут. Компьютер может шуметь, это нормально.",
                "check" => "Первый запуск на новом компьютере бывает долгим.",
                "download" => preparation.Total > 0
                    ? $"{Math.Floor(100.0 * preparation.Done / preparation.Total)} % · {Size(preparation.Done)} из {Size(preparation.Total)}."
                    : $"Скачано {Size(preparation.Done)}.",
                _ => "Смотрим, что уже есть.",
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
        MainButton.Content = downloading ? "Продолжить" : preparation.Error != null ? "Попробовать ещё раз" : "Скачать";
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
