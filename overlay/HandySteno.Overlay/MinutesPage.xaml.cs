using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Connections of the minutes. The key goes to the core and is never shown again.</summary>
public partial class MinutesPage : UserControl
{
    private const string Provider = "gemini";
    private CallClient client = null!;
    private bool replacing, saving;

    public MinutesPage() => InitializeComponent();

    internal void Use(CallClient value)
    {
        client = value;
        client.PropertyChanged += (_, _) => Draw();
        Draw();
    }

    private void Draw()
    {
        var key = client.MinutesModels.FirstOrDefault(item => item.Id == Provider)?.Key;
        var ready = key is "saved" or "memory";
        KeyState.Text = key switch
        {
            "saved" => "Ключ сохранён. Отправлять ли текст, вы решаете для каждого звонка.",
            "memory" => "Ключ действует, пока открыта программа. Отправлять ли текст, вы решаете для каждого звонка.",
            _ => "Текст звонка уходит в Google, только если вы разрешили это для звонка. Час разговора стоит примерно 4 цента.",
        };
        KeyForm.Visibility = !ready || replacing ? Visibility.Visible : Visibility.Collapsed;
        KeyActions.Visibility = ready && !replacing ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = !saving && client.Connected && KeyBox.Password.Trim() != "" && PaidBox.IsChecked == true;
        var local = client.MinutesModels.FirstOrDefault(item => item.Id == "ollama")?.Model;
        LocalText.Text = $"Работает на этом компьютере, текст никуда не уходит. Нужны запущенная Ollama и модель {local}. " +
                         "Во время звонка находит меньше половины пунктов, после звонка — больше.";
    }

    private void Edited(object sender, RoutedEventArgs e) => Draw();

    private void Replace(object sender, RoutedEventArgs e)
    {
        replacing = true;
        Draw();
        KeyBox.Focus();
    }

    private async void Save(object sender, RoutedEventArgs e) => await Send(KeyBox.Password.Trim());

    private async void Forget(object sender, RoutedEventArgs e) => await Send(null);

    private async Task Send(string? key)
    {
        saving = true;
        ProblemText.Text = "";
        Draw();
        try
        {
            await client.SetModelKeyAsync(Provider, key, PaidBox.IsChecked == true, key != null && RememberBox.IsChecked == true);
            replacing = false;
            PaidBox.IsChecked = false;
            KeyBox.Clear();
        }
        catch (CoreException error) { ProblemText.Text = error.Message; }
        saving = false;
        Draw();
    }

    private void OpenKeys(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true })?.Dispose();
}
