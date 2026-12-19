using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HandySteno.Overlay;

/// <summary>
/// The small window over the icon near the clock (design/two-windows-plan.md, «меню у часов»).
/// It hides when the user clicks elsewhere or presses Esc. The right click opens the same menu.
/// </summary>
public partial class TrayMenu : Window
{
    private TrayState? state;
    private long hidden;
    private string? stateTold, tipTold;

    internal event Action<TrayAction, Rect?, Rect?>? Chosen;
    internal event Action<Rect?, Rect?>? Settings;
    internal event Action<TrayAction, Rect?, Rect?>? Preparing;
    private (double X, double Y) slide = (0, 16);
    private bool moving, closeRequested;
    private TrayMenuWatch? watch;

    public TrayMenu()
    {
        InitializeComponent();
        IsVisibleChanged += Watched;
        Watch(SettingsButton, SettingsIcon, () => TrayAction.Settings);
        Watch(RecordsButton, RecordsIcon, () => TrayAction.Records);
        Watch(RecordButton, RecordIcon, () => state?.MenuRecord ?? TrayAction.None);
    }

    private void Watch(Button button, FrameworkElement icon, Func<TrayAction> action)
    {
        void Prepare()
        {
            if (!IsVisible || moving || !button.IsEnabled) return;
            Preparing?.Invoke(action(), DesktopFlight.ScreenBounds(button), DesktopFlight.ScreenBounds(icon));
        }
        button.MouseEnter += (_, _) => Prepare();
        button.GotKeyboardFocus += (_, _) => Prepare();
    }

    /// <summary>A click on the icon while the menu is open closes it: the press comes before the icon's message.</summary>
    internal bool Ready => IsVisible && !moving;

    /// <summary>The menu opens without the keyboard, so the flyout of hidden icons stays open; the first key takes it.</summary>
    private void Watched(object sender, DependencyPropertyChangedEventArgs e)
    {
        watch?.Dispose();
        watch = IsVisible ? new TrayMenuWatch(this, () => Dispatcher.InvokeAsync(Close2), Pressed) : null;
    }

    private bool Pressed(int key)
    {
        const int tab = 0x09, enter = 0x0D, escape = 0x1B, space = 0x20, left = 0x25, down = 0x28;
        if (IsActive || !IsVisible) return false;
        if (key == escape)
        {
            Dispatcher.InvokeAsync(Close2);
            return true;
        }
        if (key is tab or enter or space or >= left and <= down)
        {
            // Taken before Windows delivers this key, so the menu itself gets it.
            Native.NoActivate(this, false);
            Activate();
        }
        return false;
    }

    internal bool JustHidden => Environment.TickCount64 - hidden < 300;

    internal async void Show(TrayState now, System.Drawing.Rectangle? icon)
    {
        Draw(now);
        if (moving) return;
        moving = true;
        closeRequested = false;
        try
        {
            // Like the flyouts of Windows 11: the window stands in place, its content slides in and fades in.
            var animate = RayMotion.Current.Allows(RayRole.Morph);
            Card.Opacity = animate ? 0 : 1;
            Native.NoActivate(this, true);
            if (!IsVisible) Show();
            if (icon is { } place) slide = Native.PlaceOver(this, place);
            if (animate) await Move(slide, (0, 0), 1, OpenTime, EasingMode.EaseOut);
        }
        finally { moving = false; }
        if (!IsVisible) return;
        if (closeRequested) { Close2(); return; }
        var actions = new[] { RecordButton, RecordsButton, ExitButton };
        var first = KeyboardGuide.First(actions.Select(button => button.IsEnabled).ToArray());
        if (first >= 0) actions[first].Focus();
    }

    /// <summary>The items in reading order: the settings icon in the header, then the actions below.</summary>
    private Button[] Items => [SettingsButton, RecordButton, RecordsButton, ExitButton];

    internal void Draw(TrayState now)
    {
        state = now;
        StateText.Text = now.Tip.Replace("Стенограф: ", "") is var text && text.Length > 0 ? char.ToUpper(text[0]) + text[1..] : text;
        TipText.Text = now.Recording ? "Окно звонка можно спрятать — запись идёт дальше" : "";
        TipText.Visibility = TipText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // «Запись не идёт» tells nothing: the state shows only while something happens.
        StateBox.Visibility = now.Tip == TrayState.Idle ? Visibility.Collapsed : Visibility.Visible;
        Announce.Changed(StateText, StateText.Text, ref stateTold);
        Announce.Changed(TipText, TipText.Text, ref tipTold);
        RecordText.Text = now.MenuRecord is TrayAction.Start or TrayAction.Prepare ? "Начать стенограмму" : now.Record;
        System.Windows.Automation.AutomationProperties.SetName(RecordButton, RecordText.Text);
        RecordIcon.Icon = now.Recording ? MenuIcon.Stop : MenuIcon.Record;
        RecordButton.IsEnabled = now.MenuRecord != TrayAction.None;
        ExitButton.Content = now.Exit;
    }

    private void Choose(TrayAction action, FrameworkElement? button = null, FrameworkElement? icon = null)
    {
        if (moving) return;
        (icon as MenuIconView)?.Hover?.Reset();
        var from = button == null ? null : DesktopFlight.ScreenBounds(button);
        var sign = icon == null ? null : DesktopFlight.ScreenBounds(icon);
        HideNow();
        Chosen?.Invoke(action, from, sign);
    }

    private void Record(object sender, RoutedEventArgs e) { if (state is { } now) Choose(now.MenuRecord, RecordButton, RecordIcon); }
    private void Records(object sender, RoutedEventArgs e) => Choose(TrayAction.Records, RecordsButton, RecordsIcon);
    private void Exit(object sender, RoutedEventArgs e) => Choose(TrayAction.Exit);

    internal void SetUpdateDot(bool newer) => MenuIconView.UpdateDot(SettingsButton, NewDot, newer);

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (moving) return;
        SettingsIcon.Hover?.Reset();
        var from = DesktopFlight.ScreenBounds(SettingsButton);
        var sign = DesktopFlight.ScreenBounds(SettingsIcon);
        HideNow();
        Settings?.Invoke(from, sign);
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

    internal async void Close2()
    {
        if (!IsVisible) return;
        if (moving) { closeRequested = true; return; }
        moving = true;
        hidden = Environment.TickCount64;
        try
        {
            if (RayMotion.Current.Allows(RayRole.Morph)) await Move((0, 0), slide, 0, CloseTime, EasingMode.EaseIn);
            Hide();
        }
        finally { moving = false; }
    }

    private static readonly TimeSpan OpenTime = TimeSpan.FromMilliseconds(200), CloseTime = TimeSpan.FromMilliseconds(120);

    /// <summary>Animated on the composition thread, so a busy window thread does not make it jerk.</summary>
    private Task Move((double X, double Y) from, (double X, double Y) to, double opacity, TimeSpan time, EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        var shift = new TranslateTransform(from.X, from.Y);
        Card.RenderTransform = shift;
        var done = new TaskCompletionSource();
        var fade = new DoubleAnimation(opacity, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) => { Card.Opacity = opacity; done.TrySetResult(); };
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from.X, to.X, time) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from.Y, to.Y, time) { EasingFunction = ease });
        Card.BeginAnimation(OpacityProperty, fade);
        return done.Task;
    }

    private void HideNow()
    {
        hidden = Environment.TickCount64;
        Hide();
    }
}
