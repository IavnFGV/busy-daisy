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
    private bool wantsPrecise;
    private string modelFailure = "";

    public SettingsPage() => InitializeComponent();

    internal event Action? MicCheckStarted;

    /// <param name="models">Null for an invented call, which needs no models.</param>
    public void Use(CallClient value, Preparation? models)
    {
        (client, preparation) = (value, models);
        if (preparation != null) preparation.Changed += Draw;
        client.PropertyChanged += (_, _) => ((App)Application.Current).Guard(Draw);
        IsVisibleChanged += (_, _) => { if (IsVisible) DrawStartup(); }; // Windows has a switch of its own.
        UseWindows();
        DrawStartup();
        Draw();
        this.FollowLanguage(() =>
        {
            drawing = true;
            DaysBox.Items.Clear(); // DrawSound makes them again.
            ModelBox.Items.Clear();
            drawing = false;
            if (app != null) DrawCapture();
            DrawStartup();
            Draw();
        });
    }

    private void SwitchStartup(object sender, RoutedEventArgs e)
    {
        DrawStartup(refused: !WindowsStart.Set(StartupBox.IsChecked == true));
        (Application.Current as App)?.TellState();
    }

    private void DrawStartup(bool refused = false)
    {
        StartupBox.IsChecked = WindowsStart.On;
        StartupText.Text = refused ? Speech.Text("settings.windows-did-not-let")
            : Speech.Text("settings.the-program-goes");
    }

    /// <summary>The choices of the windows themselves: hidden from screen sharing and the scale of the player. The core does not know them.</summary>
    private App? app;
    private bool captureUnsaved, drawn;

    private void UseWindows()
    {
        app = Application.Current as App;
        if (app == null) return;
        app.ScaleZoomChanged += DrawZoom;
        app.Privacy.Changed += DrawCapture;
        DrawWindows();
        drawn = true;
    }

    internal void Release()
    {
        if (app == null) return;
        app.ScaleZoomChanged -= DrawZoom;
        app.Privacy.Changed -= DrawCapture;
    }

    internal void DrawWindows()
    {
        if (app == null) return;
        CaptureBox.IsChecked = app.Options.HideFromCapture;
        DrawZoom();
        DrawCapture();
    }

    internal void CaptureSaved()
    {
        captureUnsaved = app!.OptionsUnsaved;
        DrawWindows();
    }

    private void SwitchCapture(object sender, RoutedEventArgs e)
    {
        app!.HideFromCapture(CaptureBox.IsChecked == true);
        CaptureSaved();
    }

    private void DrawCapture()
    {
        CaptureProblem.Text = app!.Privacy.Refused
            ? Speech.Text("settings.windows-did-not-let-the-windows")
            : captureUnsaved ? Speech.Text("settings.the-choice-works-now-but") : "";
        CaptureProblem.Visibility = CaptureProblem.Text != "" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DrawZoom() => (app!.Options.ScaleZoomMode == "fisheye" ? ZoomFish : ZoomLoupe).IsChecked = true;

    private void ChooseZoom(object sender, RoutedEventArgs e)
    {
        if (drawn) app!.ChooseScaleZoom(sender == ZoomFish ? "fisheye" : "loupe");
    }

    /// <summary>The choices the core keeps. False when it did not answer.</summary>
    internal async Task<bool> ResetAsync()
    {
        DrawStartup();
        wantsPrecise = false;
        if (client!.Recordings is not { SoundDays: null }) await SaveDays(null);
        if (client.Recordings is not { SpeechModel: "gigaam" }) await SaveModel("gigaam");
        return failure == "" && modelFailure == "" && !client.CoreLost;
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
        FolderText.Text = folder?.Folder ?? Speech.Text("settings.unknown-processing-does-not-answer");
        ProblemText.Text = failure != "" ? failure
            : folder is { Cloud: true } ? Speech.Text("settings.onedrive-copies-this-folder-so") : "";
        ProblemText.Visibility = ProblemText.Text != "" ? Visibility.Visible : Visibility.Collapsed;
        ChooseButton.IsEnabled = OpenButton.IsEnabled = folder != null && !client.CoreLost;
        ResetButton.Visibility = folder is { Default: false } && !client.CoreLost ? Visibility.Visible : Visibility.Collapsed;
        DrawSound(folder);
        DrawModel(folder);
        DrawSpeakers();
        MicPanel.Visibility = client.Microphone != null && !client.CoreLost ? Visibility.Visible : Visibility.Collapsed;
        MicButton.IsEnabled = client.Phase is Phase.Loading or Phase.Live && client.Microphone is { Present: true };
        MicNote.Visibility = MicButton.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        MicProblem.Text = micFailure;
        MicProblem.Visibility = micFailure != "" ? Visibility.Visible : Visibility.Collapsed;
        VdPanel.Visibility = client.VdImport is { Found: true } && folder != null ? Visibility.Visible : Visibility.Collapsed;
        var moving = importing || VdText.Moving(client);
        VdButton.IsEnabled = !moving && !client.CoreLost;
        VdResult.Text = moving ? VdText.Working(client) : vdResult;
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
        ChooseButton.Style = (Style)FindResource(asked == null && !Offers ? "Primary" : typeof(Button)); // One main button at a time.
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
                DaysText.Text = Speech.Many("settings.sound-to-bin", old.Count) +
                                Speech.Text("settings.you-will-not-be-able", CallsText.Size(old.Sum(call => call.Sound)));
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

    /// <summary>The question about the download is on the page.</summary>
    private bool Offers => (wantsPrecise || client?.Recordings is { SpeechModel: "gigaam" }) && preparation is { Ready: true, Precise: false, Busy: false };

    private bool Preparing => preparation is { Busy: true, Goal: Preparation.ForPrecise };

    private void DrawModel(RecordingsFolder? folder)
    {
        ModelPanel.Visibility = folder != null ? Visibility.Visible : Visibility.Collapsed;
        if (folder == null) return;
        var precise = folder.SpeechModel == "gigaam";
        var problem = modelFailure != "" ? modelFailure : preparation is { Goal: Preparation.ForPrecise, Precise: false } ? preparation.Error : null;
        ModelBox.IsEnabled = !client!.CoreLost && !Preparing && preparation is not { Ready: false };
        ModelQuestion.Visibility = Offers ? Visibility.Visible : Visibility.Collapsed;
        ModelStop.Visibility = Preparing ? Visibility.Visible : Visibility.Collapsed;
        ModelStop.IsEnabled = preparation is not { Stopping: true };
        ModelText.Text = Preparing ? preparation!.Step switch
            {
                "download" => Speech.Text("settings.downloading-the-model-of", PreparationPage.Size(preparation.Done), PreparationPage.Size(preparation.Total)),
                "compress" or "check" => Speech.Text("settings.fitting-the-model-to-this"),
                _ => Speech.Text("settings.starting"),
            }
            : problem ?? (Offers ? Speech.Text("settings.the-model-is-downloaded-once", PreparationPage.Size(preparation!.PreciseSize))
            : precise ? Speech.Text("settings.two-models-check-each-other") : Speech.Text("settings.one-model-for-other-languages"));
        ModelText.SetResourceReference(TextBlock.ForegroundProperty, !Preparing && problem != null ? "Warning" : "Ink");
        if (ModelBox.IsDropDownOpen) return;
        drawing = true;
        if (ModelBox.Items.Count == 0)
        {
            ModelBox.Items.Add(new ComboBoxItem { Content = Speech.Text("settings.russian-english-ukrainian"), Tag = "gigaam" });
            ModelBox.Items.Add(new ComboBoxItem { Content = Speech.Text("settings.other-languages"), Tag = "parakeet" });
        }
        ModelBox.SelectedIndex = folder.SpeechModel == "gigaam" || wantsPrecise || Preparing ? 0 : 1;
        drawing = false;
    }

    private async void ChooseModel(object sender, SelectionChangedEventArgs e)
    {
        if (drawing || ModelBox.SelectedItem is not ComboBoxItem { Tag: string model }) return;
        modelFailure = "";
        wantsPrecise = model == "gigaam" && preparation is { Precise: false };
        if (wantsPrecise) Draw(); // The download is asked about first.
        else await SaveModel(model);
    }

    private async void PrepareModel(object sender, RoutedEventArgs e)
    {
        modelFailure = "";
        await preparation!.RunAsync(Preparation.ForPrecise);
        if (!preparation.Precise) return; // Paused or failed: the question stays, the download continues from there.
        wantsPrecise = false;
        await SaveModel("gigaam");
    }

    private void StopModel(object sender, RoutedEventArgs e) => preparation!.Stop();

    /// <summary>The model that was there stays, and nothing is asked again.</summary>
    private async void ForgetModel(object sender, RoutedEventArgs e)
    {
        wantsPrecise = false;
        await SaveModel("parakeet");
    }

    private async Task SaveModel(string model)
    {
        modelFailure = "";
        try { await client!.ChooseModelAsync(model); }
        catch (CoreException error) { modelFailure = error.Message; }
        Draw();
    }

    private void DrawSpeakers()
    {
        if (preparation is not { Ready: true })
        {
            SpeakersText.Text = preparation == null ? Speech.Text("settings.telling-speakers-apart-is-not") : Speech.Text("settings.download-the-main-models-first");
            KeyPanel.Visibility = StopButton.Visibility = Visibility.Collapsed;
            return;
        }
        var mine = preparation.Goal == Preparation.ForSpeakers;
        var (ready, busy) = (preparation.Speakers, preparation.Busy && mine);
        var error = mine ? preparation.Error : null;
        SpeakersText.Text = ready ? Speech.Text("settings.on-speakers-get-numbers")
            : busy ? preparation.Step switch
            {
                "download" => Speech.Text("settings.downloading-the-model-of", PreparationPage.Size(preparation.Done), PreparationPage.Size(preparation.Total)),
                "tool" => Speech.Text("settings.installing-a-temporary-tool-about"),
                "convert" => Speech.Text("settings.preparing-the-model-almost-there"),
                _ => Speech.Text("settings.starting"),
            }
            : error ?? Speech.Text("settings.now-everyone-but-you");
        SpeakersText.SetResourceReference(TextBlock.ForegroundProperty, !ready && !busy && error != null ? "Warning" : "Ink");
        KeyPanel.Visibility = ready || busy ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = !ready && busy ? Visibility.Visible : Visibility.Collapsed;
        KeyChanged(this, new());
    }

    private void KeyChanged(object sender, RoutedEventArgs e) =>
        SpeakersButton.IsEnabled = KeyBox.Password.Trim() != "" && preparation is { Busy: false };

    private async void PrepareSpeakers(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        KeyBox.Clear();
        await preparation!.RunAsync(Preparation.ForSpeakers, key);
    }

    private void StopSpeakers(object sender, RoutedEventArgs e) => preparation!.Stop();

    private void OpenTerms(object sender, RoutedEventArgs e) => Browse("https://huggingface.co/pyannote/speaker-diarization-community-1");

    private void OpenKeys(object sender, RoutedEventArgs e) => Browse("https://huggingface.co/settings/tokens");

    private static void Browse(string address) =>
        Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();

    private async void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Speech.Text("settings.recordings-folder") };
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
        failure = Directory.Exists(folder) ? "" : Speech.Text("settings.the-folder-does-not-exist");
        if (failure == "") Process.Start(new ProcessStartInfo(folder!) { UseShellExecute = true })?.Dispose();
        Draw();
    }
}
