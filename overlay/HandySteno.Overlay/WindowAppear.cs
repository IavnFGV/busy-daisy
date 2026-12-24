using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HandySteno.Overlay;

/// <summary>Transition 3: a window opened at launch shows up with a light growth, 0.92 → 1 in 0.35 s.</summary>
internal static class WindowAppear
{
    public static readonly TimeSpan Time = TimeSpan.FromSeconds(Timings.Get("appear").Seconds);
    public const double From = .92;

    public static void Play(Window window)
    {
        if (window.Content is not FrameworkElement root || !RayMotion.Current.Allows(RayRole.Morph)) return;
        var scale = new ScaleTransform(From, From);
        root.RenderTransformOrigin = new Point(.5, .5);
        root.RenderTransform = scale;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(From, 1, Time) { EasingFunction = ease };
        grow.Completed += (_, _) => root.RenderTransform = Transform.Identity;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        root.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, Time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }
}
