using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using BusyGarden.Support;
using BusyGarden.Wpf;
using BusyGarden.Wpf.Pages;
using DownloadState = HandySteno.Overlay.DownloadState;
using HandySteno.Client;

namespace HandySteno.Overlay;

internal enum SettingsSection { Recording, Speakers, Minutes, Appearance, Update, Feedback, About }

public partial class SettingsWindow : BusyGardenWindow
{
    private readonly App app = (App)Application.Current;
    private readonly CallSupport support;
    private readonly Size minimum;
    private bool captureUnsaved;
    private Func<bool>? freeze;
    private Func<Task>? restart;

    internal SettingsWindow(CallClient client, Preparation? preparation, CallSupport support)
    {
        this.support = support;
        InitializeComponent();
        minimum = new Size(MinWidth, MinHeight);
        // Placed before the flight measures where to land.
        IsVisibleChanged += (_, _) => { if (IsVisible && Owner != null) Native.PlaceSettings(this, Owner, minimum); };
        SettingsScreen.Use(client, preparation);
        SettingsScreen.MicCheckStarted += () =>
        {
            MicCheckStarted?.Invoke();
            Close(); // The check goes on in the window of the call.
        };
        MinutesScreen.Use(client);
        ConnectPages();
        this.FollowLanguage(() =>
        {
            ConnectPages();
            DrawUpdate();
            DrawCapture();
            DrawAnimation();
        });
        UpdateScreen.Checked += DrawUpdate;
        DrawUpdate();

        PaletteChoices.Chosen += app.KeepPalette;
        DrawChoices();
        DrawZoomChoice();
        app.ScaleZoomChanged += DrawZoomChoice;
        themesReady = true;
        DrawThemeText();
        app.ThemeChanged += DrawThemeText;
        CaptureBox.IsChecked = app.Options.HideFromCapture;
        app.Privacy.Changed += DrawCapture;
        DrawCapture();
        RayMotion.Current.Changed += DrawAnimation;
        DrawAnimation();
        Closed += (_, _) =>
        {
            app.ThemeChanged -= DrawThemeText;
            app.ScaleZoomChanged -= DrawZoomChoice;
            app.Privacy.Changed -= DrawCapture;
            RayMotion.Current.Changed -= DrawAnimation;
        };
    }

    private void ConnectPages()
    {
        FeedbackScreen.Connect(support.Feedback, Speech.Text("settings.the-journal-may-contain"));
        AboutScreen.Connect(new AboutInfo(Speech.Text("settings.daisy"), Speech.Text("settings.transcribes-calls-the-sound-never"), support.App.Version,
            Speech.Text("settings.the-english-word-daisy-grew") +
            Speech.Text("settings.and-in-1961-at-bell") +
            Speech.Text("settings.the-program-opens-up"))
        {
            Links = [(Speech.Text("settings.source-code"), new Uri($"https://github.com/{support.App.Repo}")), (Speech.Text("settings.known-issues"), new Uri($"https://github.com/{support.App.Repo}/issues"))],
            Network = Speech.Text("settings.the-program-asks-github-once") +
                Speech.Text("settings.the-text-of-a-call"),
            Licenses = Speech.Text("settings.audio-and-video-are-read"),
        }, new FlowerSign { BloomOnHover = true });
        var version = support.App.Version;
        VersionText.Text = Speech.Text("common.version", UpdatePage.Title(version));
    }

    internal event Action? UpdateChanged, MicCheckStarted;

    /// <summary>The program looked by itself and may have found a new version.</summary>
    internal void UpdateLooked() => DrawUpdate();
    internal void UpdateWorkChanged() => UpdateScreen.WorkChanged();

    internal void ConnectUpdate(UpdateInstall installer, Func<bool> busy, Func<bool> freeze, Action unfreeze, Func<Task> close)
    {
        (this.freeze, restart) = (freeze, close);
        UpdateScreen.Connect(new UpdateSource(support.App, support.Updates)
        {
            Download = support.Download, Install = installer, Busy = busy, Freeze = freeze, Unfreeze = unfreeze, Close = close,
            Daily = () => app.Options.CheckUpdates, DailyChosen = app.KeepUpdates, LaterText = Speech.Text("settings.install-after-the-call"),
            Installing = InstallPicture.Movie(),
            Report = words =>
            {
                FeedbackScreen.Problem(words);
                Navigation.SelectedIndex = (int)SettingsSection.Feedback;
            },
        });
        // Our flower fills with the download instead of a bar.
        var ring = new DownloadRing { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center };
        ring.SetResourceReference(DownloadRing.FromProperty, "Accent");
        ring.SetResourceReference(DownloadRing.ToProperty, "Others");
        ring.SetResourceReference(DownloadRing.RestProperty, "Muted");
        UpdateScreen.ProgressView = ring;
        var failed = false;
        UpdateScreen.Progressed += (share, state) =>
        {
            var now = Enum.Parse<DownloadState>(state.ToString());
            if (failed && now == DownloadState.Running && share is null or 0) ring.Begin(); // The file is taken anew.
            failed = now == DownloadState.Interrupted;
            ring.Set(share, now);
        };
        var asking = false;
        UpdateScreen.Ready += () =>
        {
            if (asking) return;
            asking = true;
            Native.Notice(app.Options.HideFromCapture, Speech.Text("settings.the-update-is-downloaded-restart"), Speech.Text("common.busy-daisy"),
                yes: () => Dispatcher.BeginInvoke(() => _ = UpdateScreen.RestartAsync()),
                closed: () => Dispatcher.BeginInvoke(() => asking = false));
        };
    }

    /// <summary>The last installation has failed; the page offers a report about it.</summary>
    internal void UpdateFailed(string message) => UpdateScreen.Failed(message);

    /// <summary>Demo: the way the windows go after an update, without one.</summary>
    internal void RestartDemo()
    {
        if (freeze!()) _ = restart!();
    }

    /// <param name="from">The button or the place on the screen the window flies out of and back into.</param>
    internal void Open(Window owner, SettingsSection section, Action<SettingsWindow> from, bool problem = false, string? message = null)
    {
        if (!IsVisible && Owner != owner) Owner = owner;
        CaptureBox.IsChecked = app.Options.HideFromCapture;
        if (problem) FeedbackScreen.Problem(message);
        if (Navigation.SelectedIndex == (int)section && section == SettingsSection.Update) UpdateScreen.Begin();
        Navigation.SelectedIndex = (int)section;
        from(this);
        if (section == SettingsSection.Feedback && FeedbackScreen.FocusCurrent()) return;
        (Navigation.SelectedItem as ListBoxItem)?.Focus();
    }

    /// <summary>Flies away before the program ends for an update.</summary>
    internal async Task LeaveAsync()
    {
        var gone = new TaskCompletionSource();
        void Hidden(object sender, DependencyPropertyChangedEventArgs e) { if (!IsVisible) gone.TrySetResult(); }
        IsVisibleChanged += Hidden;
        Close();
        await Task.WhenAny(gone.Task, Task.Delay(2000)); // The program ends in any case.
        IsVisibleChanged -= Hidden;
    }

    internal void CloseWithOwner()
    {
        UpdateScreen.Stop();
        CloseForGood();
    }

    private void SelectSection(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Navigation || Navigation.SelectedIndex < 0) return;
        var section = (SettingsSection)Navigation.SelectedIndex;
        SettingsScreen.ShowSpeakers(section == SettingsSection.Speakers);
        FrameworkElement chosen = section switch
        {
            SettingsSection.Minutes => MinutesScreen,
            SettingsSection.Appearance => AppearanceScreen,
            SettingsSection.Update => UpdateScreen,
            SettingsSection.Feedback => FeedbackScreen,
            SettingsSection.About => AboutScreen,
            _ => SettingsScreen,
        };
        foreach (var page in new FrameworkElement[] { SettingsScreen, MinutesScreen, AppearanceScreen, UpdateScreen, FeedbackScreen, AboutScreen })
            page.Visibility = page == chosen ? Visibility.Visible : Visibility.Collapsed;
        if (section == SettingsSection.Update) UpdateScreen.Begin();
    }

    private void DrawUpdate()
    {
        var newer = support.Updates.State == UpdateState.Available;
        NewDot.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(UpdateItem, newer ? Speech.Text("settings.update-a-new-version") : Speech.Text("settings.update"));
        UpdateChanged?.Invoke();
    }

    /// <summary>The dot of a new version on a gear.</summary>
    internal static void UpdateDot(Button gear, FrameworkElement dot, bool newer)
    {
        dot.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
        var name = newer ? Speech.Text("settings.settings-a-new-version") : Speech.Text("common.settings");
        gear.ToolTip = name;
        AutomationProperties.SetName(gear, name);
    }

    private void SwitchCapture(object sender, RoutedEventArgs e)
    {
        app.HideFromCapture(CaptureBox.IsChecked == true);
        captureUnsaved = app.OptionsUnsaved;
        DrawCapture();
    }

    private void SwitchAnimation(object sender, RoutedEventArgs e) => app.ChooseAnimation(AnimationBox.IsChecked == true);

    private void DrawAnimation()
    {
        AnimationBox.IsChecked = RayMotion.Current.User;
        var still = Speech.Text("settings.without-animation-the-ray-signs");
        // The setting itself needs no explanation, the other reasons do.
        AnimationText.Text = RayMotion.Current is { User: true, Reason: { } reason } ? $"{reason} {still}" : still;
    }

    private void DrawCapture()
    {
        CaptureProblem.Text = app.Privacy.Refused
            ? Speech.Text("settings.windows-did-not-let-the-windows")
            : captureUnsaved ? Speech.Text("settings.the-choice-works-now-but") : "";
        CaptureProblem.Visibility = CaptureProblem.Text != "" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DrawZoomChoice() => (app.Options.ScaleZoomMode == "fisheye" ? ZoomFish : ZoomLoupe).IsChecked = true;

    private void ChooseZoom(object sender, RoutedEventArgs e)
    {
        if (themesReady) app.ChooseScaleZoom(sender == ZoomFish ? "fisheye" : "loupe");
    }

    private bool themesReady;

    private void DrawChoices()
    {
        (app.Options.Theme switch { "light" => ThemeLight, "dark" => ThemeDark, _ => ThemeSystem }).IsChecked = true;
        (app.Options.Language switch { "ru" => LanguageRussian, "en" => LanguageEnglish, _ => LanguageSystem }).IsChecked = true;
    }

    private void AskReset(object sender, RoutedEventArgs e)
    {
        AskReset(true);
        ResetText.Visibility = Visibility.Collapsed;
        ResetNo.Focus();
        ResetQuestion.UpdateLayout();
        ResetQuestion.BringIntoView();
    }

    private void ForgetReset(object sender, RoutedEventArgs e)
    {
        AskReset(false);
        ResetButton.Focus();
    }

    private void AskReset(bool ask)
    {
        ResetQuestion.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
        ResetButton.Visibility = ask ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ConfirmReset(object sender, RoutedEventArgs e)
    {
        app.ResetOptions();
        DrawChoices(); // The options are already the usual ones, so the choices have nothing to keep.
        CaptureBox.IsChecked = app.Options.HideFromCapture;
        captureUnsaved = app.OptionsUnsaved;
        DrawCapture();
        AskReset(false);
        ResetButton.Focus();
        var kept = await SettingsScreen.ResetAsync();
        ResetText.Text = app.OptionsUnsaved ? Speech.Text("settings.the-settings-work-now-but")
            : !kept ? Speech.Text("settings.done-but-how-long")
            : Speech.Text("settings.done-the-settings-are-as");
        ResetText.Visibility = Visibility.Visible;
    }

    private void ChooseLanguage(object sender, RoutedEventArgs e)
    {
        if (!themesReady) return;
        var chosen = sender == LanguageRussian ? "ru" : sender == LanguageEnglish ? "en" : null;
        if (chosen == app.Options.Language) return;
        app.ChooseLanguage(chosen);
    }

    private void ChooseTheme(object sender, RoutedEventArgs e)
    {
        if (!themesReady) return;
        app.ChooseTheme(sender == ThemeLight ? "light" : sender == ThemeDark ? "dark" : null);
    }

    private void DrawThemeText()
    {
        ThemeText.Visibility = SystemParameters.HighContrast ? Visibility.Visible : Visibility.Collapsed;
    }
}
