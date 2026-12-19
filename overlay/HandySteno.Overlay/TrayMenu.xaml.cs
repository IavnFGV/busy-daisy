using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HandySteno.Overlay;

/// <summary>
/// The small window over the icon near the clock (design/two-windows-plan.md, «меню у часов»).
/// It hides when the user clicks elsewhere or presses Esc. The right click keeps the menu of Windows itself.
/// </summary>
public partial class TrayMenu : Window
{
    private TrayState? state;
    private long hidden;
    private string? stateTold, tipTold;

    internal event Action<TrayAction>? Chosen;
    internal event Action<FrameworkElement>? Settings;

    public TrayMenu() => InitializeComponent();

    /// <summary>A click on the icon while the menu is open closes it; Windows deactivates the menu first.</summary>
    internal bool JustHidden => Environment.TickCount64 - hidden < 300;

    internal void Show(TrayState now, System.Drawing.Rectangle? icon)
    {
        Draw(now);
        if (!IsVisible) Show();
        if (icon is { } place) Native.PlaceOver(this, place);
        Activate();
        var actions = new[] { RecordButton, WindowButton, ExitButton };
        var first = KeyboardGuide.First(actions.Select(button => button.IsEnabled).ToArray());
        if (first >= 0) actions[first].Focus();
    }

    /// <summary>The items in reading order: the settings icon in the header, then the actions below.</summary>
    private Button[] Items => [SettingsButton, RecordButton, WindowButton, ExitButton];

    internal void Draw(TrayState now)
    {
        state = now;
        StateText.Text = now.Tip.Replace("Стенограф: ", "") is var text && text.Length > 0 ? char.ToUpper(text[0]) + text[1..] : text;
        TipText.Text = now.Recording ? "Окно звонка можно спрятать — запись идёт дальше" : "";
        TipText.Visibility = TipText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Announce.Changed(StateText, StateText.Text, ref stateTold);
        Announce.Changed(TipText, TipText.Text, ref tipTold);
        RecordButton.Content = now.Record;
        RecordButton.IsEnabled = now.Action != TrayAction.None;
        WindowButton.Content = now.Window;
        ExitButton.Content = now.Exit;
    }

    private void Choose(TrayAction action)
    {
        Close2();
        Chosen?.Invoke(action);
    }

    private void Record(object sender, RoutedEventArgs e) { if (state is { } now) Choose(now.Action); }
    private void ToggleWindow(object sender, RoutedEventArgs e) => Choose(TrayAction.ToggleWindow);
    private void Exit(object sender, RoutedEventArgs e) => Choose(TrayAction.Exit);

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        Close2();
        Settings?.Invoke(SettingsButton);
    }

    private void Key(object sender, KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close2();
            return;
        }
        var step = e.Key switch
        {
            System.Windows.Input.Key.Up or System.Windows.Input.Key.Left => -1,
            System.Windows.Input.Key.Down or System.Windows.Input.Key.Right => 1,
            _ => 0,
        };
        if (step == 0) return;
        e.Handled = true;
        var items = Items;
        var at = Array.IndexOf(items, Keyboard.FocusedElement as Button);
        var next = KeyboardGuide.Move(at, items.Select(button => button.IsEnabled).ToArray(), step);
        if (next >= 0) items[next].Focus();
    }

    private void Away(object sender, EventArgs e) => Close2();

    private void Close2()
    {
        if (!IsVisible) return;
        hidden = Environment.TickCount64;
        Hide();
    }
}
