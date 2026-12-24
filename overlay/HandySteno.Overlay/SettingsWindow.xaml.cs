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
        FeedbackScreen.Connect(support.Feedback, Speech.Of("В журнале могут быть модель гарнитуры и сведения о её кнопке. Звука, текста звонков и имён собеседников в журнале нет.", "The journal may contain the headset model and facts about its button. It has no sound, no text of calls and no names of speakers."));
        AboutScreen.Connect(new AboutInfo(Speech.Of("Ромашка", "Daisy"), Speech.Of("Расшифровывает звонки. Звук не уходит с компьютера.", "Transcribes calls. The sound never leaves the computer."), support.App.Version,
            Speech.Of("Английское daisy выросло из древнеанглийского «глаз дня»: цветок раскрывается на рассвете и закрывается к ночи. ", "The English word daisy grew out of the Old English for “day’s eye”: the flower opens at dawn and closes for the night. ") +
            Speech.Of("А песню Daisy Bell в 1961 году в Bell Labs спел компьютер IBM, один из первых поющих компьютеров.\n\n", "And in 1961 at Bell Labs an IBM computer, one of the first to sing, sang the song Daisy Bell.\n\n") +
            Speech.Of("Программа открывается навстречу разговору и превращает голос в текст. Её герой – хвостик ромашки: в каждом значке он становится главной частью.", "The program opens up to a conversation and turns voice into text. Its hero is the little tail of the daisy: in every icon it becomes the main part."))
        {
            Links = [(Speech.Of("Исходный код", "Source code"), new Uri($"https://github.com/{support.App.Repo}")), (Speech.Of("Известные задачи", "Known issues"), new Uri($"https://github.com/{support.App.Repo}/issues"))],
            Network = Speech.Of("Программа обращается к GitHub раз в сутки, чтобы узнать о новой версии, и скачивает её по вашему нажатию. Модели берёт с Hugging Face, инструмент для их подготовки – с PyPI и PyTorch. ", "The program asks GitHub once a day about a new version and downloads it when you click. Models come from Hugging Face, the tool that prepares them from PyPI and PyTorch. ") +
                Speech.Of("Текст звонка уходит выбранному сервису, только если вы разрешили протокол для этой записи. Письмо разработчику отправляется по нажатию, вместе с ним уходят версии программы и Windows, случайный номер этой установки и журнал работы. Звук не отправляется никогда.", "The text of a call goes to the service you chose only if you allowed minutes for that recording. A message to the developer is sent when you click, together with the versions of the program and Windows, a random number of this installation and the work log. Sound is never sent."),
            Licenses = Speech.Of("Аудио и видео читает FFmpeg, лицензия LGPL. Все библиотеки и лицензии перечислены в файле THIRD-PARTY.md в папке программы.", "Audio and video are read by FFmpeg, LGPL licence. All libraries and licences are listed in THIRD-PARTY.md in the program folder."),
        }, new FlowerSign { BloomOnHover = true });
        var version = support.App.Version;
        VersionText.Text = Speech.Of($"Версия {UpdatePage.Title(version)}", $"Version {UpdatePage.Title(version)}");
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
            Daily = () => app.Options.CheckUpdates, DailyChosen = app.KeepUpdates, LaterText = Speech.Of("Поставить после звонка", "Install after the call"),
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
            Native.Notice(app.Options.HideFromCapture, Speech.Of("Обновление скачано. Перезапустить сейчас?", "The update is downloaded. Restart now?"), Speech.Of("Ромашка", "Busy Daisy"),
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
        AutomationProperties.SetName(UpdateItem, newer ? Speech.Of("Обновление, есть новая версия", "Update, a new version is available") : Speech.Of("Обновление", "Update"));
        UpdateChanged?.Invoke();
    }

    /// <summary>The dot of a new version on a gear.</summary>
    internal static void UpdateDot(Button gear, FrameworkElement dot, bool newer)
    {
        dot.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
        var name = newer ? Speech.Of("Настройки, есть новая версия", "Settings, a new version is available") : Speech.Of("Настройки", "Settings");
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
        var still = Speech.Of("Без анимации знаки из лучей сразу показывают итог: ход работы, говорящие и значки остаются.", "Without animation the ray signs show the result at once: progress, speakers and icons stay.");
        // The setting itself needs no explanation, the other reasons do.
        AnimationText.Text = RayMotion.Current is { User: true, Reason: { } reason } ? $"{reason} {still}" : still;
    }

    private void DrawCapture()
    {
        CaptureProblem.Text = app.Privacy.Refused
            ? Speech.Of("Windows не дала спрятать окна: на демонстрации их увидят. Нужна Windows 10 версии 2004 или новее.", "Windows did not let the windows hide: they will be seen when you share the screen. Windows 10 version 2004 or later is needed.")
            : captureUnsaved ? Speech.Of("Сейчас выбор действует, но сохранить его не удалось. После перезапуска программы проверьте его ещё раз.", "The choice works now, but could not be saved. Check it again after restarting the program.") : "";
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
        var language = app.Options.Language;
        app.ResetOptions();
        DrawChoices(); // The options are already the usual ones, so the choices have nothing to keep.
        if (language != null) LanguageText.Visibility = Visibility.Visible;
        CaptureBox.IsChecked = app.Options.HideFromCapture;
        captureUnsaved = app.OptionsUnsaved;
        DrawCapture();
        AskReset(false);
        ResetButton.Focus();
        var kept = await SettingsScreen.ResetAsync();
        ResetText.Text = app.OptionsUnsaved ? Speech.Of("Настройки действуют, но сохранить их не удалось.", "The settings work now, but could not be saved.")
            : !kept ? Speech.Of("Готово, но срок хранения звука остался прежним: обработка не отвечает.", "Done, but how long the sound is kept has not changed: processing does not answer.")
            : Speech.Of("Готово. Настройки как при первом запуске.", "Done. The settings are as at the first start.");
        ResetText.Visibility = Visibility.Visible;
    }

    private void ChooseLanguage(object sender, RoutedEventArgs e)
    {
        if (!themesReady) return;
        var chosen = sender == LanguageRussian ? "ru" : sender == LanguageEnglish ? "en" : null;
        if (chosen == app.Options.Language) return;
        app.KeepLanguage(chosen);
        LanguageText.Visibility = Visibility.Visible;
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
