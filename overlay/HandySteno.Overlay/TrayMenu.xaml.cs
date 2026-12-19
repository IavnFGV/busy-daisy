using System.Windows;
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

    internal event Action<TrayAction, Rect?, Rect?>? Chosen;
    internal event Action<Rect?, Rect?>? Settings;
    private Rect? trayBounds;
    private bool moving, closeRequested;

    public TrayMenu() => InitializeComponent();

    /// <summary>A click on the icon while the menu is open closes it; Windows deactivates the menu first.</summary>
    internal bool Ready => IsVisible && !moving;

    internal bool JustHidden => Environment.TickCount64 - hidden < 300;

    internal async void Show(TrayState now, System.Drawing.Rectangle? icon)
    {
        Draw(now);
        if (moving) return;
        moving = true;
        closeRequested = false;
        trayBounds = DesktopFlight.TrayBounds(icon);
        try
        {
            await DesktopFlight.Arrive(this, HeaderSign, trayBounds, open: () =>
            {
                if (!IsVisible) Show();
                if (icon is { } place) Native.PlaceOver(this, place);
            });
        }
        finally { moving = false; }
        if (!IsVisible) return;
        if (closeRequested) { Close2(); return; }
        Activate();
        (RecordButton.IsEnabled ? RecordButton : WindowButton).Focus();
    }

    internal void Draw(TrayState now)
    {
        state = now;
        StateText.Text = now.Tip.Replace("Стенограф: ", "") is var text && text.Length > 0 ? char.ToUpper(text[0]) + text[1..] : text;
        TipText.Text = now.Recording ? "Окно звонка можно спрятать — запись идёт дальше" : "";
        TipText.Visibility = TipText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecordText.Text = now.MenuRecord is TrayAction.Start or TrayAction.Prepare ? "Записать звонок" : now.Record;
        System.Windows.Automation.AutomationProperties.SetName(RecordButton, RecordText.Text);
        RecordIcon.Icon = now.Recording ? MenuIcon.Stop : MenuIcon.Record;
        RecordButton.IsEnabled = now.MenuRecord != TrayAction.None;
        WindowText.Text = now.Window;
        System.Windows.Automation.AutomationProperties.SetName(WindowButton, now.Window);
        ExitButton.Content = now.Exit;
    }

    private void Choose(TrayAction action, FrameworkElement? button = null, FrameworkElement? icon = null)
    {
        if (moving) return;
        var from = button == null ? null : DesktopFlight.ScreenBounds(button);
        var sign = icon == null ? null : DesktopFlight.ScreenBounds(icon);
        HideNow();
        Chosen?.Invoke(action, from, sign);
    }

    private void Record(object sender, RoutedEventArgs e) { if (state is { } now) Choose(now.MenuRecord, RecordButton, RecordIcon); }
    private void Records(object sender, RoutedEventArgs e) => Choose(TrayAction.Records, RecordsButton, RecordsIcon);
    private void ToggleWindow(object sender, RoutedEventArgs e) => Choose(TrayAction.ToggleWindow);
    private void Exit(object sender, RoutedEventArgs e) => Choose(TrayAction.Exit);

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (moving) return;
        var from = DesktopFlight.ScreenBounds(SettingsButton);
        var sign = DesktopFlight.ScreenBounds(SettingsIcon);
        HideNow();
        Settings?.Invoke(from, sign);
    }

    private void Key(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape) return;
        e.Handled = true;
        Close2();
    }

    private void Away(object sender, EventArgs e) => Close2();

    internal async void Close2()
    {
        if (!IsVisible) return;
        if (moving) { closeRequested = true; return; }
        moving = true;
        hidden = Environment.TickCount64;
        try { await DesktopFlight.Depart(this, HeaderSign, trayBounds); }
        finally { moving = false; }
    }

    private void HideNow()
    {
        hidden = Environment.TickCount64;
        Hide();
    }
}
