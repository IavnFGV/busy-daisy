using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>The last seconds of loudness as bars. Silence leaves a row of dots, so it is visible too.</summary>
public sealed class LevelStrip : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(LevelStrip),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private const double Bar = 3, Step = 5;
    private readonly Queue<double> levels = new();

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>A peak from 0 to 1 as loudness from 0 to 1, in decibels, as the ear hears it.</summary>
    public static double Loudness(double peak) => Math.Clamp((20 * Math.Log10(Math.Max(peak, 1e-6)) + 55) / 50, 0, 1);

    /// <summary>Adds a peak from 0 to 1.</summary>
    public void Push(double peak)
    {
        levels.Enqueue(Loudness(peak));
        while (levels.Count > 400) levels.Dequeue();
        InvalidateVisual();
    }

    public void Clear()
    {
        levels.Clear();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        var count = (int)((ActualWidth + Step - Bar) / Step);
        var shown = levels.Skip(Math.Max(0, levels.Count - count)).ToArray();
        for (var i = 0; i < count; i++)
        {
            var level = i - (count - shown.Length) is >= 0 and var at ? shown[at] : 0;
            var height = Math.Max(Bar, level * ActualHeight);
            context.PushOpacity(level > 0 ? 1 : 0.35);
            context.DrawRoundedRectangle(Fill, null, new Rect(i * Step, (ActualHeight - height) / 2, Bar, height), 1.5, 1.5);
            context.Pop();
        }
    }
}
