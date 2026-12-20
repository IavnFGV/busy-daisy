using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace HandySteno.Overlay;

internal sealed class RayHover
{
    private readonly MenuIconView icon;
    private readonly FrameworkElement? owner;
    private readonly Stopwatch clock = new();
    private readonly RayTicker ticker;
    private SignHoverFrame frame, from;
    private bool hovered, pressed;
    private bool Header => owner == null;
    private bool WaveAllowed => Allowed && RayMotion.Current.Allows(RayRole.Wave);
    private bool Allowed => RayMotion.Current.Allows(RayRole.Morph);

    internal RayHover(MenuIconView icon, FrameworkElement? owner = null)
    {
        this.icon = icon;
        this.owner = owner;
        frame = from = SignHoverFrame.Rest(Header);
        ticker = new RayTicker(() => CompositionTarget.Rendering += Frame,
            () => CompositionTarget.Rendering -= Frame);
        icon.IsVisibleChanged += (_, _) => VisibleChanged();
        if (owner != null)
        {
            owner.MouseEnter += (_, _) => Refresh();
            owner.MouseLeave += (_, _) => Refresh();
            owner.IsKeyboardFocusWithinChanged += (_, _) => Refresh();
            owner.IsEnabledChanged += (_, _) => Refresh();
            owner.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => Press()), true);
        }
        VisibleChanged();
    }

    private void VisibleChanged()
    {
        RayMotion.Current.Changed -= Refresh;
        if (icon.IsVisible)
        {
            RayMotion.Current.Changed += Refresh;
            Refresh();
        }
        else Reset();
    }

    private void Refresh()
    {
        if (!icon.IsVisible || !Allowed) Reset();
        else if (owner != null)
            SetHovered(owner.IsEnabled && owner.IsMouseOver, owner.IsEnabled && owner.IsKeyboardFocusWithin);
        else Draw();
    }

    internal void SetHovered(bool mouse, bool focused = false)
    {
        if (!mouse && !focused) pressed = false;
        SetActive((mouse || focused) && !pressed);
    }

    internal void Toggle() => SetActive(!hovered);
    internal void Leave() => SetActive(false);

    private void Press()
    {
        pressed = true;
        Leave();
    }

    private void SetActive(bool active)
    {
        if (!Allowed) { Reset(); return; }
        if (hovered == active) return;
        hovered = active;
        from = frame;
        clock.Restart();
        Draw();
    }

    internal void Reset()
    {
        hovered = pressed = false;
        frame = from = SignHoverFrame.Rest(Header);
        clock.Reset();
        Draw();
    }

    private void Frame(object? sender, EventArgs e)
    {
        if (!Allowed) { Reset(); return; }
        var seconds = clock.Elapsed.TotalSeconds;
        frame = hovered ? from.Enter(seconds, Header, Allowed, WaveAllowed) : from.Return(seconds, Header, Allowed);
        Draw();
    }

    private void Draw()
    {
        if (!WaveAllowed) frame = frame with { Life = default };
        icon.Morph = frame.Morph;
        icon.Live = frame.Life;
        icon.Shake = frame.Shake;
        ticker.Want(hovered || frame != SignHoverFrame.Rest(Header));
    }
}
