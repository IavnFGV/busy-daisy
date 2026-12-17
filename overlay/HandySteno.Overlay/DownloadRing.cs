using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace HandySteno.Overlay;

public sealed class DownloadRing : FrameworkElement
{
    public static readonly DependencyProperty FromProperty = Colored(nameof(From));
    public static readonly DependencyProperty ToProperty = Colored(nameof(To));
    public static readonly DependencyProperty RestProperty = Colored(nameof(Rest));

    private readonly DispatcherTimer timer = new(DispatcherPriority.Render)
        { Interval = TimeSpan.FromSeconds(1.0 / 30) };
    private DownloadShape? shape;
    private TaskCompletionSource? settling;
    private Window? window, owner;
    private long tickedAt;
    private double? share;
    private DownloadState state = DownloadState.Paused;

    public DownloadRing()
    {
        timer.Tick += Tick;
        IsVisibleChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged += MotionChanged;
            window = Window.GetWindow(this);
            owner = window?.Owner;
            if (window != null) window.StateChanged += WindowChanged;
            if (owner != null) owner.StateChanged += WindowChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            SystemParameters.StaticPropertyChanged -= MotionChanged;
            if (window != null) window.StateChanged -= WindowChanged;
            if (owner != null) owner.StateChanged -= WindowChanged;
            (window, owner) = (null, null);
            timer.Stop();
            settling?.TrySetResult();
        };
    }

    public SolidColorBrush From { get => (SolidColorBrush)GetValue(FromProperty); set => SetValue(FromProperty, value); }
    public SolidColorBrush To { get => (SolidColorBrush)GetValue(ToProperty); set => SetValue(ToProperty, value); }
    public SolidColorBrush Rest { get => (SolidColorBrush)GetValue(RestProperty); set => SetValue(RestProperty, value); }

    // Chosen once, independently, for a new download. A resume keeps both.
    public DownloadArrow? Arrow { get; set; }
    public DownloadFill? Fill { get; set; }
    internal Task Settled => settling?.Task ?? Task.CompletedTask;

    public void Begin()
    {
        var arrow = Arrow ?? Choice<DownloadArrow>("HANDY_STENO_DOWNLOAD_ARROW") ?? (DownloadArrow)Random.Shared.Next(2);
        var fill = Fill ?? Choice<DownloadFill>("HANDY_STENO_DOWNLOAD_FILL") ?? (DownloadFill)Random.Shared.Next(2);
        shape = new DownloadShape(arrow, fill);
        state = DownloadState.Paused;
        share = null;
        settling?.TrySetResult();
        settling = null;
        Refresh();
    }

    public void Set(double? fraction, DownloadState status)
    {
        var value = fraction is { } known && double.IsFinite(known) ? Math.Clamp(known, 0, 1) : (double?)null;
        if (shape == null) Begin();
        if (value == share && status == state) return;
        if (status == DownloadState.Done && state != status)
            settling = new(TaskCreationOptions.RunContinuationsAsynchronously);
        else if (status != DownloadState.Done) settling?.TrySetResult();
        (share, state) = (value, status);
        Refresh();
    }

    private static T? Choice<T>(string name) where T : struct, Enum =>
        Enum.TryParse<T>(Environment.GetEnvironmentVariable(name), true, out var value) && Enum.IsDefined(value) ? value : null;

    private static DependencyProperty Colored(string name) => DependencyProperty.Register(name, typeof(SolidColorBrush),
        typeof(DownloadRing), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private void MotionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Dispatcher.BeginInvoke(Refresh);
    }

    private void WindowChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        if (shape == null) return;
        var still = !SystemParameters.ClientAreaAnimation;
        var visible = IsLoaded && IsVisible && window?.WindowState != WindowState.Minimized && owner?.WindowState != WindowState.Minimized;
        if (still || !visible && state == DownloadState.Done) shape.JumpTo(share, state);
        if (!still && visible && shape.Moving(state))
        {
            if (!timer.IsEnabled)
            {
                tickedAt = Stopwatch.GetTimestamp();
                timer.Start();
            }
        }
        else
        {
            timer.Stop();
            settling?.TrySetResult();
        }
        InvalidateVisual();
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        shape!.Advance(Math.Min(.05, Stopwatch.GetElapsedTime(tickedAt, now).TotalSeconds), share, state);
        tickedAt = now;
        Refresh();
    }

    protected override void OnRender(DrawingContext context)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2 / 1.34;
        if (shape == null || radius <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        foreach (var stroke in shape.Frame(share, state, !SystemParameters.ClientAreaAnimation, 1.5 / radius,
            Rgb(From.Color), Rgb(To.Color), Rgb(Rest.Color)))
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)(stroke.Ink >> 16), (byte)(stroke.Ink >> 8), (byte)stroke.Ink));
            var pen = new Pen(brush, stroke.Width * radius)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (stroke.Clip is { } clips)
            {
                var clip = new GeometryGroup();
                foreach (var rect in clips)
                    clip.Children.Add(new RectangleGeometry(new Rect(At(new(rect.Left, rect.Top)), At(new(rect.Right, rect.Bottom)))));
                context.PushClip(clip);
            }
            context.PushOpacity(stroke.Opacity);
            if (stroke.Paths is [[var a, var b]]) context.DrawLine(pen, At(a), At(b));
            else
            {
                var path = new StreamGeometry();
                using (var points = path.Open())
                    foreach (var line in stroke.Paths)
                    {
                        points.BeginFigure(At(line[0]), false, false);
                        points.PolyLineTo(line.Skip(1).Select(At).ToArray(), true, false);
                    }
                context.DrawGeometry(null, pen, path);
            }
            context.Pop();
            if (stroke.Clip != null) context.Pop();
        }

        Point At(DownloadPoint point) => new(center.X + point.X * radius, center.Y + point.Y * radius);
        static int Rgb(Color color) => (color.R << 16) | (color.G << 8) | color.B;
    }
}
