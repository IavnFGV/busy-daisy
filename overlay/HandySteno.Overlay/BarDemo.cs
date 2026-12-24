using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace HandySteno.Overlay;

public partial class OverlayWindow
{
    /// <summary>
    /// Folds the window into the bar and back while the invented call goes on: --demo --bar-check report.txt.
    /// Then the language changes there and back with the windows open. A layout of the conversation that never settles holds the window forever, so another thread watches it (#228).
    /// </summary>
    internal async void BarCheck(string report)
    {
        const int presses = 24;
        var pressed = 0;
        var alive = Stopwatch.StartNew();
        var watch = new Thread(() =>
        {
            while (true)
            {
                var answer = Dispatcher.InvokeAsync(alive.Restart, System.Windows.Threading.DispatcherPriority.Send);
                Thread.Sleep(500);
                if (alive.Elapsed < TimeSpan.FromSeconds(15)) continue;
                answer.Abort();
                File.WriteAllText(report, $"Сбой: окно не отвечает 15 секунд после нажатия {pressed} из {presses}.");
                Environment.Exit(1);
            }
        }) { IsBackground = true };
        try
        {
            // The freeze needs the motion of the window, and a server has it switched off.
            RayMotion.Current.User = RayMotion.Current.System = true;
            (Width, Height) = (452, 632);
            await Until(() => client.Connected && StartButton.IsEnabled, "Демо не подключилось.");
            watch.Start();
            Minutes().PrepareCall!();
            await Until(() => IsVisible && Opacity == 1 && !DesktopFlight.Flying && StartButton.IsVisible, "Окно звонка не открылось.");
            StartButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Until(() => Recording && FoldButton.IsVisible, "Звонок не начался.");
            await Task.Delay(4000);
            // The rows must come while the bar folds and unfolds, and be more than the window shows.
            while (pressed < presses || client.Feed.Count < 10)
            {
                if (pressed > presses * 3) throw new InvalidOperationException($"Реплик только {client.Feed.Count}.");
                pressed++;
                FoldButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Task.Delay(1500);
            }
            if (bar) SetBar(false);
            OpenMinutes(calls: true);
            await Until(() => Minutes().IsVisible && !DesktopFlight.Flying, "Записи не открылись.");
            OpenSettings(SettingsButton, SettingsSection.Appearance);
            await Until(() => settings.IsVisible && !DesktopFlight.Flying, "Настройки не открылись.");
            var (first, second) = (Speech.Russian ? "ru" : "en", Speech.Russian ? "en" : "ru");
            foreach (var (from, to) in new[] { (first, second), (second, first) })
            {
                app.ChooseLanguage(to);
                var old = new List<string>();
                foreach (var section in Enum.GetValues<SettingsSection>())
                {
                    settings.Navigation.SelectedIndex = (int)section;
                    await Task.Delay(700);
                    old.AddRange(Left(from, to).Select(text => $"{section}: {text}"));
                }
                if (old.Count > 0) throw new InvalidOperationException($"После смены языка на {to} остались:\n{string.Join("\n", old)}");
            }
            if (failure != "" || !Recording) throw new InvalidOperationException("Смена языка помешала звонку. " + failure);
            File.WriteAllText(report, $"Нажатий: {pressed}, реплик: {client.Feed.Count}. Окно отвечает, язык в открытых окнах меняется.");
        }
        catch (Exception error)
        {
            File.WriteAllText(report, "Сбой: " + error.Message);
            Environment.ExitCode = 1;
        }
        Environment.Exit(Environment.ExitCode);

        // Phrases of the earlier language that open windows still show. What people say in the call is not in the dictionary.
        static string[] Left(string from, string to)
        {
            var (was, now) = (Words(from), Words(to));
            return [.. Application.Current.Windows.OfType<Window>().Where(window => window.IsLoaded).SelectMany(Shown).Distinct()
                .Where(text => was.Contains(text) && !now.Contains(text) && text != "Русский")];
        }

        static HashSet<string> Words(string language)
        {
            using var file = typeof(App).Assembly.GetManifestResourceStream($"texts/{language}.json")!;
            return [.. JsonSerializer.Deserialize<Dictionary<string, string>>(file)!.Values];
        }

        static IEnumerable<string> Shown(DependencyObject root)
        {
            var (waiting, seen) = (new Stack<DependencyObject>([root]), new HashSet<DependencyObject>());
            while (waiting.TryPop(out var part))
            {
                // What is hidden is drawn when it is shown.
                if (!seen.Add(part) || part is UIElement { IsVisible: false }) continue;
                object?[] said = [(part as TextBlock)?.Text, (part as ContentControl)?.Content, (part as FrameworkElement)?.ToolTip, (part as Window)?.Title, AutomationProperties.GetName(part)];
                foreach (var text in said.OfType<string>()) yield return text;
                foreach (var child in LogicalTreeHelper.GetChildren(part).OfType<DependencyObject>()) waiting.Push(child);
                if (part is not Visual) continue;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++) waiting.Push(VisualTreeHelper.GetChild(part, i));
            }
        }

        // The first start on a server is slow.
        static async Task Until(Func<bool> ready, string message)
        {
            for (var i = 0; !ready(); i++)
            {
                if (i == 600) throw new InvalidOperationException(message);
                await Task.Delay(50);
            }
        }
    }
}
