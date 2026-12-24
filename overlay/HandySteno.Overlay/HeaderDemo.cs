using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using HandySteno.Client;

namespace HandySteno.Overlay;

public partial class OverlayWindow
{
    /// <summary>
    /// The narrowest call window with every word the header may say: --demo --header-check report.txt, a picture beside the report.
    /// The language is HANDY_STENO_LANG (#243).
    /// </summary>
    internal async void HeaderCheck(string report)
    {
        var log = new List<string>();
        try
        {
            await DemoReady(() => client.Connected && StartButton.IsEnabled, "Демо не подключилось.");
            Minutes().PrepareCall!();
            await DemoReady(() => IsVisible && Opacity == 1 && !DesktopFlight.Flying && StartButton.IsVisible, "Окно звонка не открылось.");
            StartButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await DemoReady(() => client.Phase == Phase.Live && Meters.IsVisible && MicState.Text != "", "Звонок не начался.");
            foreach (var width in new[] { MinWidth, 452 })
            {
                Width = width;
                await Task.Delay(500);
                UpdateLayout();
                DemoSnapshot.Save(this, Path.ChangeExtension(report, null) + $"-{width:0}.png");
                // Nothing is drawn between these lines, so the words put by hand stay until they are measured.
                foreach (var clock in new[] { "12:34", "1:02:34" })
                foreach (var (word, again) in new[] { ("common.stop", false), ("call.saving", false), ("common.try-again", false), ("", true) })
                {
                    ClockText.Text = clock;
                    if (!again) StopButton.Content = Speech.Text(word);
                    Show(StopButton, !again);
                    Show(AgainButton, again);
                    UpdateLayout();
                    Add($"{width:0}, {clock}, {(again ? AgainButton.Content : StopButton.Content)}", HeaderLayout.Buttons(Header, ClockText).Concat(HeaderLayout.Words(Header)));
                }
                foreach (var state in new[] { "call.no-sound", "sound.not-recorded", "sound.seems-to-be-on", "sound.state-unknown", "sound.microphone-off", "sound.check-the-microphone", "sound.quiet", "sound.sound" })
                {
                    MicState.Text = SystemState.Text = Speech.Text(state);
                    UpdateLayout();
                    Add($"{width:0}, {MicState.Text}", HeaderLayout.Words(Meters));
                }
                Loading.Say(Speech.Text("call.saving-the-call"), "TextSize");
                Show(Loading, true);
                UpdateLayout();
                Add($"{width:0}, {Loading.Label.Text}", HeaderLayout.InRing(Loading.Label, Loading.Ring));
                Draw();
            }
        }
        catch (Exception error)
        {
            log.Add("Сбой: " + error.Message);
            Environment.ExitCode = 1;
        }
        File.WriteAllLines(report, log);
        Environment.Exit(Environment.ExitCode);

        void Add(string what, IEnumerable<string> found)
        {
            var troubles = found.ToArray();
            log.Add($"{what}: {(troubles.Length == 0 ? "да" : "НЕТ. " + string.Join("; ", troubles))}");
            if (troubles.Length > 0) Environment.ExitCode = 1;
        }
    }

    /// <summary>The first start on a server is slow.</summary>
    private static async Task DemoReady(Func<bool> ready, string message)
    {
        for (var i = 0; !ready(); i++)
        {
            if (i == 600) throw new InvalidOperationException(message);
            await Task.Delay(50);
        }
    }
}
