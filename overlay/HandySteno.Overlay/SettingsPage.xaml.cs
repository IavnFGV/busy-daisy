using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using HandySteno.Client;
using Microsoft.Win32;

namespace HandySteno.Overlay;

/// <summary>Settings of the program. The core keeps them, the page only shows and changes them.</summary>
public partial class SettingsPage : UserControl
{
    private CallClient? client;
    private Preparation? preparation;
    private string failure = "";

    public SettingsPage() => InitializeComponent();

    /// <param name="models">Null for an invented call, which needs no models.</param>
    public void Use(CallClient value, Preparation? models)
    {
        (client, preparation) = (value, models);
        if (preparation != null) preparation.Changed += Draw;
        client.PropertyChanged += (_, _) => Draw();
        Draw();
    }

    internal void ShowSpeakers(bool speakers)
    {
        var visibility = speakers ? Visibility.Visible : Visibility.Collapsed;
        if (SpeakersPanel.Visibility == visibility) return;
        SpeakersPanel.Visibility = visibility;
        RecordingPanel.Visibility = speakers ? Visibility.Collapsed : Visibility.Visible;
        PageScroll.ScrollToTop();
    }

    private void Draw()
    {
        var folder = client!.Recordings;
        FolderText.Text = folder?.Folder ?? "Неизвестна: обработка не отвечает.";
        ProblemText.Text = failure != "" ? failure
            : folder is { Cloud: true } ? "Эту папку копирует OneDrive: записи звонков уйдут в облако. Лучше выбрать другую." : "";
        ProblemText.Visibility = ProblemText.Text != "" ? Visibility.Visible : Visibility.Collapsed;
        ChooseButton.IsEnabled = OpenButton.IsEnabled = folder != null && !client.CoreLost;
        ResetButton.Visibility = folder is { Default: false } && !client.CoreLost ? Visibility.Visible : Visibility.Collapsed;
        DrawSpeakers();
    }

    private void DrawSpeakers()
    {
        if (preparation is not { Ready: true })
        {
            SpeakersText.Text = preparation == null ? "Различение собеседников здесь недоступно." : "Сначала скачайте основные модели.";
            KeyPanel.Visibility = StopButton.Visibility = Visibility.Collapsed;
            return;
        }
        var (ready, busy) = (preparation.Speakers, preparation.Busy);
        SpeakersText.Text = ready ? "Включено. Собеседники получают номера, а имена можно вписать во время звонка."
            : busy ? preparation.Step switch
            {
                "download" => $"Скачиваем модель: {PreparationPage.Size(preparation.Done)} из {PreparationPage.Size(preparation.Total)}.",
                "tool" => "Ставим временный инструмент, около 400 МБ. Несколько минут.",
                "convert" => "Готовим модель. Осталось немного.",
                _ => "Начинаем…",
            }
            : preparation.Error ?? "Сейчас все, кроме вас, подписаны «Собеседники». Модель бесплатная, но авторы просят войти на Hugging Face.";
        SpeakersText.SetResourceReference(TextBlock.ForegroundProperty, !ready && !busy && preparation.Error != null ? "Warning" : "Ink");
        KeyPanel.Visibility = ready || busy ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = !ready && busy ? Visibility.Visible : Visibility.Collapsed;
        SpeakersButton.IsEnabled = KeyBox.Password.Trim() != "";
    }

    private void KeyChanged(object sender, RoutedEventArgs e) => SpeakersButton.IsEnabled = KeyBox.Password.Trim() != "";

    private async void PrepareSpeakers(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        KeyBox.Clear();
        await preparation!.RunAsync(speakers: true, key);
    }

    private void StopSpeakers(object sender, RoutedEventArgs e) => preparation!.Stop();

    private void OpenTerms(object sender, RoutedEventArgs e) => Browse("https://huggingface.co/pyannote/speaker-diarization-community-1");

    private void OpenKeys(object sender, RoutedEventArgs e) => Browse("https://huggingface.co/settings/tokens");

    private static void Browse(string address) =>
        Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();

    private async void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Папка записей" };
        if (Directory.Exists(client!.Recordings?.Folder)) dialog.InitialDirectory = client.Recordings.Folder;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Save(dialog.FolderName);
    }

    private async void Reset(object sender, RoutedEventArgs e) => await Save(null);

    private async Task Save(string? folder)
    {
        failure = "";
        try { await client!.SetRecordingsAsync(folder); }
        catch (CoreException error) { failure = error.Message; }
        Draw();
    }

    private void Open(object sender, RoutedEventArgs e)
    {
        var folder = client!.Recordings?.Folder;
        failure = Directory.Exists(folder) ? "" : "Папки ещё нет, она появится с первой записью.";
        if (failure == "") Process.Start(new ProcessStartInfo(folder!) { UseShellExecute = true })?.Dispose();
        Draw();
    }
}
