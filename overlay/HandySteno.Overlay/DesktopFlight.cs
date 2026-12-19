using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HandySteno.Overlay;

internal sealed class DesktopFlight : Window
{
    private const int NoActivate = 0x08000000, Transparent = 0x20, ToolWindow = 0x80;
    private const int ExtendedStyle = -20, NoFocus = 0x0010;
    private readonly Canvas canvas = new();
    private bool displayChanged;
    private readonly Border panel = new() { CornerRadius = new(14), BorderThickness = new(1) };
    private readonly RaySign daisy = new() { Width = 48, Height = 48, State = new() { Count = 24 } };

    private DesktopFlight()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Content = canvas;
        panel.SetResourceReference(Border.BackgroundProperty, "Surface");
        panel.SetResourceReference(Border.BorderBrushProperty, "Line");
        canvas.Children.Add(panel);
        canvas.Children.Add(daisy);
        DpiChanged += (_, _) => displayChanged = true;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) | NoActivate | Transparent | ToolWindow);
            SetWindowPos(handle, new IntPtr(-1), GetSystemMetrics(76), GetSystemMetrics(77),
                GetSystemMetrics(78), GetSystemMetrics(79), NoFocus);
        };
    }

    internal static Rect? ScreenBounds(FrameworkElement element) => element.IsVisible && PresentationSource.FromVisual(element) != null
        ? new Rect(element.PointToScreen(new Point()), element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight))) : null;

    internal static ImageSource? Capture(Window window, FrameworkElement sign)
    {
        if (!RayMotion.Current.Allows(RayRole.Morph) || window.Content is not FrameworkElement content) return null;
        var scale = VisualTreeHelper.GetDpi(content);
        var width = (int)Math.Ceiling(content.ActualWidth * scale.DpiScaleX);
        var height = (int)Math.Ceiling(content.ActualHeight * scale.DpiScaleY);
        if (width <= 0 || height <= 0) return null;
        var bitmap = new RenderTargetBitmap(width, height, scale.PixelsPerInchX, scale.PixelsPerInchY, PixelFormats.Pbgra32);
        sign.Opacity = 0;
        try { bitmap.Render(content); }
        finally { sign.Opacity = 1; }
        bitmap.Freeze();
        return bitmap;
    }

    internal static async Task Play(Rect? row, Rect? window, Rect? targetSign = null, ImageSource? preview = null,
        bool reverse = false, RaySignState? state = null)
    {
        if (row == null || window == null || !RayMotion.Current.Allows(RayRole.Morph)) return;
        var layer = new DesktopFlight();
        if (preview != null) layer.panel.Background = new ImageBrush(preview) { Stretch = Stretch.Fill };
        if (state != null) layer.daisy.State = state;
        layer.Show();
        layer.displayChanged = false;
        try
        {
            var from = new Rect(layer.PointFromScreen(row.Value.TopLeft), layer.PointFromScreen(row.Value.BottomRight));
            var to = new Rect(layer.PointFromScreen(window.Value.TopLeft), layer.PointFromScreen(window.Value.BottomRight));
            var target = targetSign is { } sign
                ? new Rect(layer.PointFromScreen(sign.TopLeft), layer.PointFromScreen(sign.BottomRight))
                : new Rect(to.X + 16, to.Y + 10, 32, 32);
            var watch = Stopwatch.StartNew();
            var screen = (SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            while (!layer.displayChanged && RayMotion.Current.Allows(RayRole.Morph) && screen == (SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight))
            {
                var t = Math.Min(1, watch.Elapsed.TotalSeconds / .9);
                layer.Draw(from, to, target, reverse ? 1 - t : t);
                if (t >= 1) break;
                await Task.Delay(16);
            }
        }
        finally { layer.Close(); }
    }

    private void Draw(Rect from, Rect to, Rect target, double progress)
    {
        var frame = FlightMotion.At(Box(from), Box(to), Box(target), progress);
        Place(panel, frame.Window);
        panel.Opacity = frame.WindowOpacity;
        Place(daisy, frame.Sign);
    }

    private static FlightBox Box(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private static void Place(FrameworkElement element, FlightBox box)
    {
        element.Width = box.Width;
        element.Height = box.Height;
        Canvas.SetLeft(element, box.X);
        Canvas.SetTop(element, box.Y);
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
