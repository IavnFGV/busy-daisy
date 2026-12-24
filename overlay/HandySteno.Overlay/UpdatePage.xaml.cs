using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BusyGarden.Support;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Installed version, the newest one and what changed in it.</summary>
public partial class UpdatePage : UserControl
{
    private CallSupport? support;
    private UpdateInstall? installer;
    private Func<bool> busy = () => false, freeze = () => false;
    private Action? unfreeze;
    private Func<Task>? close;
    private CancellationTokenSource? transfer;
    private BuildVersion? selected;
    private VerifiedUpdate? verified;
    private DownloadProgress progress;
    private DownloadState state = DownloadState.Paused;
    private string? problem;
    private bool DemoReady => ((App)Application.Current).Demo;
    private bool canInstall, deferred, asking, installing, stopped, checking, lastWork, restartRing;

    public UpdatePage() => InitializeComponent();

    public event Action? Changed;

    public void Use(CallSupport value)
    {
        support = value;
        Draw();
    }

    internal void Connect(UpdateInstall value, Func<bool> work, Func<bool> lockWork, Action unlockWork, Func<Task> exit)
    {
        (installer, busy, freeze, unfreeze, close) = (value, work, lockWork, unlockWork, exit);
        canInstall = value.CanInstall;
        Draw();
    }

    internal void Stop()
    {
        stopped = true;
        transfer?.Cancel();
    }

    internal void WorkChanged()
    {
        if (stopped) return;
        var working = busy();
        if (working == lastWork && selected == null) return;
        lastWork = working;
        if (working && (transfer != null || installing)) deferred = true;
        Draw();
        if (!deferred || verified == null || working || transfer != null || installing || asking) return;
        deferred = false;
        asking = true;
        var app = (App)Application.Current;
        Native.Notice(app.Options.HideFromCapture, "Обновление скачано. Перезапустить сейчас?", "Стенограф",
            yes: () => Dispatcher.BeginInvoke(() => { if (!stopped) _ = InstallAsync(); }),
            closed: () => Dispatcher.BeginInvoke(() => { asking = false; if (!stopped) Draw(); }));
    }

    public void Begin()
    {
        if (DemoReady) return;
        if (support!.Updates.State is UpdateState.NotChecked or UpdateState.Failed) _ = CheckAsync();
    }

    public async Task CheckAsync()
    {
        if (DemoReady || transfer != null || installing) return;
        var check = support!.Updates.CheckAsync();
        Draw();
        Changed?.Invoke();
        await check;
        if (selected != null && support.Updates.Newest?.Version != selected && !deferred)
        {
            selected = null;
            verified = null;
            problem = null;
        }
        Draw();
        Changed?.Invoke();
    }

    private void Draw()
    {
        var (updates, version) = (support!.Updates, support.App.Version);
        var newest = updates.Newest;
        var available = updates.State == UpdateState.Available;
        StateText.Text = installing ? "Готовимся к установке" : verified != null ? "Обновление готово"
            : checking ? "Проверяем установщик" : transfer != null ? "Скачиваем обновление" : updates.State switch
        {
            UpdateState.Available => newest!.Version.Product == version.Product ? $"Есть сборка {newest.Version.Build}"
                : $"Вышла версия {Title(newest.Version)}",
            UpdateState.Latest => "У вас последняя версия",
            UpdateState.NoReleases => "Доступных выпусков пока нет",
            UpdateState.Failed => "Не удалось проверить обновления",
            _ => "Проверяем…",
        };
        StateText.SetResourceReference(TextBlock.ForegroundProperty, updates.State == UpdateState.Failed ? "Warning" : "Ink");
        InstalledText.Text = version.Released ? $"Установлена {Title(version)}" : $"Установлена {version.Product}, собрана вручную";
        if (available && newest!.Published is { } date) InstalledText.Text += $". Новая вышла {date.LocalDateTime:d MMMM}";
        NotesText.Text = Plain(newest?.Notes ?? "");
        Show(Notes, NotesText.Text != "");
        var active = transfer != null || installing;
        Show(DownloadButton, !active && (available || selected != null));
        DownloadButton.IsEnabled = !asking && (!deferred || !busy());
        DownloadButton.Content = !canInstall ? "Скачать в браузере" : busy() ? "Поставить после звонка"
            : verified != null ? "Перезапустить" : selected != null ? "Продолжить" : "Обновить";
        Show(CancelButton, transfer != null || deferred && verified != null);
        Show(ManualButton, UpdateWork.OffersBrowser(canInstall, available || selected != null, installing));
        Show(ProgressPanel, selected != null && !restartRing);
        CheckButton.IsEnabled = !active && updates.State != UpdateState.Checking;
        Amounts.Text = progress.Total is > 0 and var total
            ? $"{Math.Floor(100.0 * progress.Done / total)} % · {PreparationPage.Size(progress.Done)} из {PreparationPage.Size(total)}"
            : progress.Done > 0 ? $"Скачано {PreparationPage.Size(progress.Done)}" : "";
        HowText.Text = problem ?? (deferred ? "Когда работа закончится, спросим, можно ли установить."
            : installing ? "Стенограф закроется и откроется снова после установки."
            : canInstall && available ? "Стенограф скачает обновление. Во время скачивания можно продолжать работу."
            : "Программа спрашивает у GitHub только список версий. О вас и звонках ничего не отправляется.");
        HowText.SetResourceReference(TextBlock.ForegroundProperty, problem == null ? "Muted" : "Warning");
        if (DemoReady)
        {
            StateText.Text = "Обновление готово";
            Show(DownloadButton, !installing);
            DownloadButton.Content = "Перезапустить";
            DownloadButton.IsEnabled = !busy();
            CheckButton.IsEnabled = false;
            Show(ManualButton, false);
            HowText.Text = "Демо: закрытие окна после обновления.";
        }
    }

    internal static string Title(BuildVersion version) => $"{version.Product}, сборка {version.Build}";

    /// <summary>Release notes are Markdown; headings and bold marks are only noise here.</summary>
    private static string Plain(string notes) => string.Join("\n", notes.Replace("\r", "").Replace("**", "").Split('\n')
        .Select(line => line.StartsWith('#') ? line.TrimStart('#', ' ') : line.StartsWith("- ") ? "• " + line[2..] : line));

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void Check(object sender, RoutedEventArgs e) => _ = CheckAsync();

    private async void Update(object sender, RoutedEventArgs e)
    {
        if (DemoReady)
        {
            if (installing || busy() || close == null || !freeze()) return;
            installing = true;
            Draw();
            await close();
            return;
        }
        if (!canInstall) { Manual(sender, e); return; }
        if (verified != null) { await InstallAsync(); return; }
        if (transfer != null || stopped) return;
        if (selected == null || restartRing)
        {
            selected ??= support!.Updates.Newest!.Version;
            Ring.Begin();
            restartRing = false;
        }
        problem = null;
        deferred = busy();
        using var cancel = transfer = new CancellationTokenSource();
        var samples = new Progress<DownloadProgress>(value =>
        {
            if (transfer != cancel || stopped) return;
            progress = value;
            checking = value.Checking;
            DrawTransfer();
        });
        state = DownloadState.Running;
        DrawTransfer();
        try
        {
            verified = await support!.Download.DownloadAsync(selected, samples, cancel.Token);
            state = DownloadState.Done;
            DrawTransfer();
            await Ring.Settled.WaitAsync(cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            state = DownloadState.Paused;
            problem = "Скачивание остановлено. Его можно продолжить.";
        }
        catch (UpdateException error)
        {
            state = DownloadState.Interrupted;
            problem = error.Message;
            if (error.Kind is "ChecksumMismatch" or "Checksums" or "Size")
            {
                progress = default;
                restartRing = true;
            }
        }
        finally
        {
            transfer = null;
            checking = false;
            if (!stopped) DrawTransfer();
        }
        if (verified == null || cancel.IsCancellationRequested || stopped) return;
        if (busy()) deferred = true;
        if (deferred) WorkChanged();
    }

    private void DrawTransfer()
    {
        Ring.Set(progress.Total is > 0 and var total ? (double)progress.Done / total : null, state);
        Draw();
    }

    private async Task InstallAsync()
    {
        if (installing || stopped || verified == null) return;
        if (busy())
        {
            deferred = true;
            Draw();
            return;
        }
        installing = true;
        deferred = false;
        problem = null;
        Draw();
        var locked = false;
        try
        {
            using var prepared = await installer!.PrepareAsync(verified);
            try
            {
                if (stopped) return;
                if (deferred || !(locked = freeze()))
                {
                    deferred = true;
                    return;
                }
                await installer.ArmAsync(prepared);
                if (stopped || deferred || busy())
                {
                    if (!stopped) deferred = true;
                    unfreeze!();
                    return;
                }
                installer.Commit(prepared);
                await close!();
            }
            finally
            {
                try { prepared.StandardInput.Close(); }
                catch (System.IO.IOException) { }
            }
        }
        catch (UpdateException error)
        {
            problem = error.Message;
            if (error.Kind == "VerifyBeforeLaunch")
            {
                verified = null;
                restartRing = true;
                progress = default;
                state = DownloadState.Interrupted;
                DrawTransfer();
            }
            if (locked) unfreeze!();
        }
        finally
        {
            installing = false;
            if (!stopped) WorkChanged();
        }
    }

    private void Cancel(object sender, RoutedEventArgs e)
    {
        transfer?.Cancel();
        deferred = false;
        Draw();
    }

    private void Manual(object sender, RoutedEventArgs e) => Open(selected is { } version
        ? UpdateChecker.DownloadAddress(support!.App, version) : support!.Updates.Newest!.Download);

    private void OpenRelease(object sender, RoutedEventArgs e) =>
        Open(support!.Updates.Newest?.Page ?? new Uri($"https://github.com/{support.App.Repo}/releases"));

    internal static void Open(Uri address) =>
        Process.Start(new ProcessStartInfo(address.ToString()) { UseShellExecute = true })?.Dispose();
}
