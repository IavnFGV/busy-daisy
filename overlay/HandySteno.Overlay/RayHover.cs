using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

internal sealed class RayHover
{
    private readonly MenuIconView icon;
    private readonly FrameworkElement? owner;
    private readonly Stopwatch clock = new();
    private readonly RayTicker ticker;
    private SignMorph morph;
    private bool Allowed => RayMotion.Current.Allows(RayRole.Morph);

    internal RayHover(MenuIconView icon, FrameworkElement? owner = null)
    {
        this.icon = icon;
        this.owner = owner;
        morph = Rest;
        ticker = new RayTicker(() => CompositionTarget.Rendering += Frame,
            () => CompositionTarget.Rendering -= Frame);
        icon.IsVisibleChanged += (_, _) => VisibleChanged();
        if (owner != null)
        {
            owner.MouseEnter += (_, _) => Refresh();
            owner.MouseLeave += (_, _) => Refresh();
            owner.IsKeyboardFocusWithinChanged += (_, _) => Refresh();
            owner.IsEnabledChanged += (_, _) => Refresh();
        }
        VisibleChanged();
    }

    private SignMorph Rest => owner == null ? SignMorph.Daisy : SignMorph.Icon;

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
            SetHovered(owner.IsEnabled && (owner.IsMouseOver || owner.IsKeyboardFocusWithin));
    }

    internal void SetHovered(bool hovered) => Start(morph.Hover(hovered, Allowed));
    internal void Toggle() => Start(morph.Toggle(Allowed));
    internal void Reset() => Start(Rest);

    private void Start(SignMorph next)
    {
        if (morph == next) return;
        morph = next;
        clock.Restart();
        Draw();
    }

    private void Frame(object? sender, EventArgs e)
    {
        morph = Allowed ? morph.Advance(clock.Elapsed.TotalSeconds) : Rest;
        clock.Restart();
        Draw();
    }

    private void Draw()
    {
        icon.Morph = morph.Value;
        ticker.Want(morph.Moving);
    }
}
