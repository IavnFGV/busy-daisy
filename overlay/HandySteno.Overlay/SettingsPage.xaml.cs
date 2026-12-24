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
    private string failure = "", micFailure = "", vdResult = "";
    private bool importing;
    private bool drawing;
    private int? asked;

    public SettingsPage() => InitializeComponent();

    internal event Action? MicCheckStarted;

    /// <param name="models">Null for an invented call, which needs no models.</param>
    public void Use(CallClient value, Preparation? models)
    {
        (client, preparation) = (value, models);
        if (preparation != null) preparation.Changed += Draw;
        client.PropertyChanged += (_, _) => ((App)Application.Current).Guard(Draw);
        IsVisibleChanged += (_, _) => { if (IsVisible) DrawStartup(); }; // Windows has a switch of its own.
        DrawStartup();
        Draw();
    }

    private void SwitchStartup(object sender, RoutedEventArgs e) => DrawStartup(refused: !WindowsStart.Set(StartupBox.IsChecked == true));

    private void DrawStartup(bool refused = false)
    {
        StartupBox.IsChecked = WindowsStart.On;
        StartupText.Text = refused ? Speech.Of("Windows не дала это поменять.", "Windows did not let this be changed.")
            : Speech.Of("Программа встанет к часам и не откроет окон. Запись сама не начнётся.", "The program goes to the clock and opens no windows. It does not start recording by itself.");
    }

    /// <summary>The choices the core keeps. False when it did not answer.</summary>
    internal async Task<bool> ResetAsync()
    {
        DrawStartup();
        if (client!.Recordings is { SoundDays: null }) return true;
        await SaveDays(null);
        return failure == "" && !client.CoreLost;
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
        FolderText.Text = folder?.Folder ?? Speech.Of("Неизвестна: обработка не отвечает.", "Unknown: processing does not answer.");
        ProblemText.Text = failure != "" ? failure
            : folder is { Cloud: true } ? Speech.Of("Эту папку копирует OneDrive: записи звонков уйдут в облако. Лучше выбрать другую.", "OneDrive copies this folder, so recordings of calls would go to the cloud. Better choose another one.") : "";
        ProblemText.Visibility = ProblemText.Text != "" ? Visibility.Visible : Visibility.Collapsed;
        ChooseButton.IsEnabled = OpenButton.IsEnabled = folder != null && !client.CoreLost;
        ResetButton.Visibility = folder is { Default: false } && !client.CoreLost ? Visibility.Visible : Visibility.Collapsed;
        DrawSound(folder);
        DrawSpeakers();
        MicPanel.Visibility = client.Microphone != null && !client.CoreLost ? Visibility.Visible : Visibility.Collapsed;
        MicButton.IsEnabled = client.Phase is Phase.Loading or Phase.Live && client.Microphone is { Present: true };
        MicNote.Visibility = MicButton.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        MicProblem.Text = micFailure;
        MicProblem.Visibility = micFailure != "" ? Visibility.Visible : Visibility.Collapsed;
        VdPanel.Visibility = client.VdImport is { Found: true } && folder != null ? Visibility.Visible : Visibility.Collapsed;
        VdButton.IsEnabled = !importing && !client.CoreLost;
        VdResult.Text = importing ? VdText.Working : vdResult;
        VdResult.Visibility = VdResult.Text != "" ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ImportVd(object sender, RoutedEventArgs e)
    {
        importing = true;
        Draw();
        try { vdResult = VdText.Report(await client!.ImportVdAsync()); }
        catch (CoreException error) { vdResult = error.Message; }
        finally { importing = false; }
        Draw();
    }

    private async void CheckMic(object sender, RoutedEventArgs e)
    {
        micFailure = "";
        try
        {
            await client!.StartMicCheckAsync();
            MicCheckStarted?.Invoke();
        }
        catch (CoreException error) { micFailure = error.Message; }
        Draw();
    }

    private void DrawSound(RecordingsFolder? folder)
    {
        SoundPanel.Visibility = folder != null ? Visibility.Visible : Visibility.Collapsed;
        if (folder == null) return;
        DaysBox.IsEnabled = !client!.CoreLost;
        ChooseButton.Style = (Style)FindResource(asked == null ? "Primary" : typeof(Button)); // One main button at a time.
        DaysQuestion.Visibility = asked != null ? Visibility.Visible : Visibility.Collapsed;
        if (DaysBox.IsDropDownOpen) return;
        drawing = true;
        // A number written into the file by hand is shown too.
        var days = new int?[] { null, 365, 90, 30, 7 }.Append(folder.SoundDays).Distinct().OrderByDescending(value => value ?? int.MaxValue).ToList();
        if (!DaysBox.Items.OfType<ComboBoxItem>().Select(item => (int?)item.Tag).SequenceEqual(days))
        {
            DaysBox.Items.Clear();
            foreach (var value in days) DaysBox.Items.Add(new ComboBoxItem { Content = CallsText.Days(value), Tag = value });
        }
        DaysBox.SelectedIndex = days.IndexOf(asked ?? folder.SoundDays);
        drawing = false;
    }

    private async void ChooseDays(object sender, SelectionChangedEventArgs e)
    {
        if (drawing || DaysBox.SelectedItem is not ComboBoxItem { Tag: var tag }) return;
        var days = (int?)tag;
        asked = null;
        if (days == client!.Recordings?.SoundDays)
        {
            Draw();
            return;
        }
        if (days is { } limit)
        {
            // Say what goes at once, before it goes.
            try { await client.ListCallsAsync(); }
            catch (CoreException error)
            {
                failure = error.Message;
                Draw();
                return;
            }
            var old = CallsText.Old(client.Calls ?? [], limit, DateTime.Now);
            if (old.Count > 0)
            {
                asked = days;
                DaysText.Text = Speech.Of($"Сразу уйдёт в корзину звук {old.Count} {MinutesText.Plural(old.Count, "звонка", "звонков", "звонков")}, ", $"The sound of {old.Count} {(old.Count == 1 ? "call" : "calls")} will go to the Recycle Bin at once, ") +
                                Speech.Of($"{CallsText.Size(old.Sum(call => call.Sound))}. Послушать его потом не получится.", $"{CallsText.Size(old.Sum(call => call.Sound))}. You will not be able to listen to it later.");
                Draw();
                DaysNo.Focus();
                return;
            }
        }
        await SaveDays(days);
    }

    private async void ConfirmDays(object sender, RoutedEventArgs e) => await SaveDays(asked);

    private void ForgetDays(object sender, RoutedEventArgs e)
    {
        asked = null;
        Draw();
    }

    private async Task SaveDays(int? days)
    {
        (failure, asked) = ("", null);
        try { await client!.KeepSoundAsync(days); }
        catch (CoreException error) { failure = error.Message; }
        Draw();
    }

    private void DrawSpeakers()
    {
        if (preparation is not { Ready: true })
        {
            SpeakersText.Text = preparation == null ? Speech.Of("Различение собеседников здесь недоступно.", "Telling speakers apart is not available here.") : Speech.Of("Сначала скачайте основные модели.", "Download the main models first.");
            KeyPanel.Visibility = StopButton.Visibility = Visibility.Collapsed;
            return;
        }
        var (ready, busy) = (preparation.Speakers, preparation.Busy);
        SpeakersText.Text = ready ? Speech.Of("Включено. Собеседники получают номера, а имена можно вписать во время звонка.", "On. Speakers get numbers, and you can enter their names during a call.")
            : busy ? preparation.Step switch
            {
                "download" => Speech.Of($"Скачиваем модель: {PreparationPage.Size(preparation.Done)} из {PreparationPage.Size(preparation.Total)}.", $"Downloading the model: {PreparationPage.Size(preparation.Done)} of {PreparationPage.Size(preparation.Total)}."),
                "tool" => Speech.Of("Ставим временный инструмент, около 400 МБ. Несколько минут.", "Installing a temporary tool, about 400 MB. A few minutes."),
                "convert" => Speech.Of("Готовим модель. Осталось немного.", "Preparing the model. Almost there."),
                _ => Speech.Of("Начинаем…", "Starting…"),
            }
            : preparation.Error ?? Speech.Of("Сейчас все, кроме вас, подписаны «Собеседники». Модель бесплатная, но авторы просят войти на Hugging Face.", "Now everyone but you is labelled “Others”. The model is free, but its authors ask you to sign in to Hugging Face.");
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
        var dialog = new OpenFolderDialog { Title = Speech.Of("Папка записей", "Recordings folder") };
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
        failure = Directory.Exists(folder) ? "" : Speech.Of("Папки ещё нет, она появится с первой записью.", "The folder does not exist yet, it appears with the first recording.");
        if (failure == "") Process.Start(new ProcessStartInfo(folder!) { UseShellExecute = true })?.Dispose();
        Draw();
    }
}
