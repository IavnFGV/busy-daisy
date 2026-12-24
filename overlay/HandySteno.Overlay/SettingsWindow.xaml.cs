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
        FeedbackScreen.Connect(support.Feedback, "В журнале могут быть модель гарнитуры и сведения о её кнопке. Звука, текста звонков и имён собеседников в журнале нет.");
        AboutScreen.Connect(new AboutInfo("Ромашка", "Расшифровывает звонки. Звук не уходит с компьютера.", support.App.Version,
            "Английское daisy выросло из древнеанглийского «глаз дня»: цветок раскрывается на рассвете и закрывается к ночи. " +
            "А песню Daisy Bell в 1961 году в Bell Labs спел компьютер IBM, один из первых поющих компьютеров.\n\n" +
            "Программа открывается навстречу разговору и превращает голос в текст. Её герой – хвостик ромашки: в каждом значке он становится главной частью.")
        {
            Links = [("Исходный код", new Uri($"https://github.com/{support.App.Repo}")), ("Известные задачи", new Uri($"https://github.com/{support.App.Repo}/issues"))],
            Licenses = "Аудио и видео читает FFmpeg, лицензия LGPL. Все библиотеки и лицензии перечислены в файле THIRD-PARTY.md в папке программы.",
        }, new FlowerSign { BloomOnHover = true });
        var version = support.App.Version;
        VersionText.Text = $"Версия {UpdatePage.Title(version)}";
        UpdateScreen.Checked += DrawUpdate;
        DrawUpdate();

        PaletteChoices.Chosen += app.KeepPalette;
        (app.Options.Theme switch { "light" => ThemeLight, "dark" => ThemeDark, _ => ThemeSystem }).IsChecked = true;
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

    internal event Action? UpdateChanged, MicCheckStarted;

    internal Task CheckUpdatesAsync() => UpdateScreen.CheckAsync();
    internal void UpdateWorkChanged() => UpdateScreen.WorkChanged();

    internal void ConnectUpdate(UpdateInstall installer, Func<bool> busy, Func<bool> freeze, Action unfreeze, Func<Task> close)
    {
        (this.freeze, restart) = (freeze, close);
        UpdateScreen.Connect(new UpdateSource(support.App, support.Updates)
        {
            Download = support.Download, Install = installer, Busy = busy, Freeze = freeze, Unfreeze = unfreeze, Close = close, LaterText = "Поставить после звонка",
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
            Native.Notice(app.Options.HideFromCapture, "Обновление скачано. Перезапустить сейчас?", "Ромашка",
                yes: () => Dispatcher.BeginInvoke(() => _ = UpdateScreen.RestartAsync()),
                closed: () => Dispatcher.BeginInvoke(() => asking = false));
        };
    }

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
        AutomationProperties.SetName(UpdateItem, newer ? "Обновление, есть новая версия" : "Обновление");
        UpdateChanged?.Invoke();
    }

    /// <summary>The dot of a new version on a gear.</summary>
    internal static void UpdateDot(Button gear, FrameworkElement dot, bool newer)
    {
        dot.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
        var name = newer ? "Настройки, есть новая версия" : "Настройки";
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
        const string still = "Без анимации знаки из лучей сразу показывают итог: ход работы, говорящие и значки остаются.";
        // The setting itself needs no explanation, the other reasons do.
        AnimationText.Text = RayMotion.Current is { User: true, Reason: { } reason } ? $"{reason} {still}" : still;
    }

    private void DrawCapture()
    {
        CaptureProblem.Text = app.Privacy.Refused
            ? "Windows не дала спрятать окна: на демонстрации их увидят. Нужна Windows 10 версии 2004 или новее."
            : captureUnsaved ? "Сейчас выбор действует, но сохранить его не удалось. После перезапуска программы проверьте его ещё раз." : "";
        CaptureProblem.Visibility = CaptureProblem.Text != "" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DrawZoomChoice() => (app.Options.ScaleZoomMode == "fisheye" ? ZoomFish : ZoomLoupe).IsChecked = true;

    private void ChooseZoom(object sender, RoutedEventArgs e)
    {
        if (themesReady) app.ChooseScaleZoom(sender == ZoomFish ? "fisheye" : "loupe");
    }

    private bool themesReady;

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
