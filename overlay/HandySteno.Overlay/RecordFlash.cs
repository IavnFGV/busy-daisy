using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace HandySteno.Overlay;

/// <summary>Transitions 13 and 49: when the call window is raised, its record dot flashes brighter for a moment.</summary>
internal static class RecordFlash
{
    public static readonly TimeSpan Time = TimeSpan.FromSeconds(MotionTimings.Seconds("record-flash"));
    public const double Swell = 1.35, Glow = 12;

    public static void Play(Ellipse dot)
    {
        if (!dot.IsVisible || !RayMotion.Current.Allows(RayRole.Morph)) return;
        var color = (dot.Fill as SolidColorBrush)?.Color ?? Colors.Red;
        var glow = new DropShadowEffect { Color = color, ShadowDepth = 0, BlurRadius = 0, Opacity = 1 };
        var scale = new ScaleTransform(1, 1);
        dot.RenderTransformOrigin = new Point(.5, .5);
        (dot.RenderTransform, dot.Effect) = (scale, glow);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var up = new DoubleAnimation(1, Swell, TimeSpan.FromTicks(Time.Ticks / 2)) { AutoReverse = true, EasingFunction = ease };
        up.Completed += (_, _) => (dot.RenderTransform, dot.Effect) = (Transform.Identity, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, up);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, up);
        glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty,
            new DoubleAnimation(0, Glow, TimeSpan.FromTicks(Time.Ticks / 2)) { AutoReverse = true, EasingFunction = ease });
    }
}
