using System.Windows;
using System.Windows.Controls;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Shown instead of the start screen until the models are on this computer.</summary>
public partial class PreparationPage : UserControl
{
    private Preparation? preparation;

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
        TitleText.Text = !busy ? "Осталось скачать модели" : step switch
        {
            "compress" => "Сжимаем модель",
            "check" => "Проверяем",
            _ => "Скачиваем модели",
        };
        DetailText.Text = !busy ? $"Это {Size(preparation.Size)}, один раз. Потом Стенограф работает без интернета, а на диске останется меньше гигабайта."
            : step switch
            {
                "compress" => "Займёт несколько минут. Компьютер может шуметь, это нормально.",
                "check" => "Первый запуск на новом компьютере бывает долгим.",
                "download" => $"{Size(preparation.Done)} из {Size(preparation.Total)}. Можно закрыть окно, потом продолжится с того же места.",
                _ => "Смотрим, что уже есть.",
            };
        ProblemText.Text = preparation.Error ?? "";
        ProblemText.Visibility = preparation.Error != null ? Visibility.Visible : Visibility.Collapsed;
        var loading = busy && step == "download" && preparation.Total > 0;
        var share = loading ? (double)preparation.Done / preparation.Total : 1;
        Ring.Share = share;
        Ring.Endless = busy && !loading;
        ShareText.Text = loading ? $"{Math.Floor(share * 100)} %" : "";
        MainButton.Content = preparation.Error != null ? "Попробовать ещё раз" : "Скачать";
        MainButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        PauseButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Press(object sender, RoutedEventArgs e)
    {
        if (preparation!.Busy) preparation.Stop();
        else await preparation.RunAsync();
    }
}
