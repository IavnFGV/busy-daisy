using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using AppSupport;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Installed version, the newest one and what changed in it.</summary>
public partial class UpdatePage : UserControl
{
    private CallSupport? support;

    public UpdatePage() => InitializeComponent();

    public event Action? Changed;

    public void Use(CallSupport value)
    {
        support = value;
        Draw();
    }

    public void Begin()
    {
        if (support!.Updates.State is UpdateState.NotChecked or UpdateState.Failed) _ = CheckAsync();
    }

    public async Task CheckAsync()
    {
        var check = support!.Updates.CheckAsync();
        Draw();
        Changed?.Invoke();
        await check;
        Draw();
        Changed?.Invoke();
    }

    private void Draw()
    {
        var (updates, version) = (support!.Updates, support.App.Version);
        var newest = updates.Newest;
        var available = updates.State == UpdateState.Available;
        StateText.Text = updates.State switch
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
        Show(DownloadButton, available);
        Show(PageButton, newest != null);
        CheckButton.IsEnabled = updates.State != UpdateState.Checking;
        HowText.Text = available
            ? "Установщик скачает браузер. Запустите его: он сам предложит закрыть программу, а записи и настройки окна останутся."
            : "Программа спрашивает у GitHub только список версий. О вас и звонках ничего не отправляется.";
    }

    internal static string Title(BuildVersion version) => $"{version.Product}, сборка {version.Build}";

    /// <summary>Release notes are Markdown; headings and bold marks are only noise here.</summary>
    private static string Plain(string notes) => string.Join("\n", notes.Replace("\r", "").Replace("**", "").Split('\n')
        .Select(line => line.StartsWith('#') ? line.TrimStart('#', ' ') : line.StartsWith("- ") ? "• " + line[2..] : line));

    private static void Show(UIElement element, bool visible) =>
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void Check(object sender, RoutedEventArgs e) => _ = CheckAsync();

    private void Download(object sender, RoutedEventArgs e) => Open(support!.Updates.Newest!.Download);

    private void OpenRelease(object sender, RoutedEventArgs e) => Open(support!.Updates.Newest!.Page);

    private static void Open(Uri address) =>
        Process.Start(new ProcessStartInfo(address.ToString()) { UseShellExecute = true })?.Dispose();
}
