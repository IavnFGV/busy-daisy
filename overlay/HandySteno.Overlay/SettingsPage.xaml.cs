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
    private string failure = "";

    public SettingsPage() => InitializeComponent();

    public event Action? Closed;

    public void Use(CallClient value)
    {
        client = value;
        client.PropertyChanged += (_, _) => Draw();
        Draw();
    }

    public void Begin()
    {
        failure = "";
        Draw();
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
    }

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

    private void Back(object sender, RoutedEventArgs e) => Closed?.Invoke();
}
