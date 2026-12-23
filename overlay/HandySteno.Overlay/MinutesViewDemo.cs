using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>--player --minutes-view-check --shots folder: ready minutes in both orders, narrow and wide, and the connection Codex.</summary>
internal sealed partial class PlayerDemo
{
    private async Task CheckMinutesView()
    {
        Directory.CreateDirectory(shots!);
        var app = (App)Application.Current;
        var list = window.MinutesList;
        void Check(bool good, string what)
        {
            log.AppendLine($"{what}: {(good ? "да" : "НЕТ")}");
            if (!good) Environment.ExitCode = 1;
        }
        string[] Words() => list.Items.Children.OfType<DockPanel>().Select(row => (string)row.Children.OfType<Button>().Last().Tag).ToArray();
        app.SaveOptions(app.Options with { MinutesByKind = false });
        foreach (var width in new[] { 1180.0, 420, 372 })
        {
            window.Width = width;
            if (width < 500) window.ProtocolTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Task.Delay(700);
            Check(list.IsVisible && list.Order.IsVisible && list.FlowChoice.IsChecked == true, $"{width}: сначала вид «По ходу»");
            Check(Words().SequenceEqual(["T1", "Q1", "D1", "A1", "A2", "Q2", "P1", "T2", "Q3", "A1", "A2"]), $"{width}: порядок разговора, поручения в конце");
            DemoSnapshot.Save(window, Path.Combine(shots!, $"flow-{width}.png"));
            list.KindChoice.IsChecked = true;
            await Task.Delay(200);
            Check(app.Options.MinutesByKind && Words()[0] == "T1" && Words()[1] == "T2", $"{width}: «По видам» собирает темы вместе и запоминается");
            DemoSnapshot.Save(window, Path.Combine(shots!, $"kinds-{width}.png"));
            list.FlowChoice.IsChecked = true;
            await Task.Delay(200);
        }
        Check(MinutesText.Copy(client.MinuteItems, list.ByFlow).StartsWith("Подготовка стенда"), "Копируется в том же порядке");
        object Model(string id, string name, string address, string? key) => new
        {
            id, name, place = "cloud", address, model = "gpt-6.2-sol", key, models = new[] { "gpt-6.3-astra", "gpt-6.2-sol", "gpt-6-luna" },
        };
        foreach (var (state, address) in new[] { ("ready", "chatgpt.com"), ("missing", "") })
        {
            core.Say(new { type = "minutes_models", minutes_models = new[] { Model("gemini", "Gemini", "g", "none"), Model("codex", "Codex", address, null) } });
            await Task.Delay(200);
            var page = new MinutesPage();
            page.Use(client);
            page.ProviderBox.SelectedIndex = 1;
            var host = new Window { Content = new Border { Child = page, Padding = new Thickness(20) }, Width = 520, Height = 420, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            host.SetResourceReference(Window.BackgroundProperty, "Surface");
            host.SetResourceReference(Window.ForegroundProperty, "Ink");
            host.Show();
            await Task.Delay(300);
            Check(page.ModelForm.IsVisible && !page.KeyForm.IsVisible && page.CheckButton.IsEnabled == (state == "ready"), $"Codex {state}: модель выбирается, ключ не спрашивается");
            DemoSnapshot.Save(host, Path.Combine(shots!, $"codex-{state}.png"));
            host.Close();
        }
    }
}
