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
    private const double PlaySeconds = .42, GatherSeconds = .45;
    private readonly Canvas canvas = new();
    private bool displayChanged;
    private static DesktopFlight? active;
    internal static bool Flying => active != null;
    private readonly MenuIconView menuIcon = new();
    private readonly Border panel = new() { CornerRadius = new(14), BorderThickness = new(1) };
    private readonly RaySign daisy = new() { Width = 48, Height = 48, State = new() { Count = 24 } };

    private DesktopFlight(System.Drawing.Rectangle bounds)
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
        Width = Height = 1;
        Content = canvas;
        panel.SetResourceReference(Border.BackgroundProperty, "Surface");
        panel.SetResourceReference(Border.BorderBrushProperty, "Line");
        canvas.Children.Add(panel);
        canvas.Children.Add(daisy);
        canvas.Children.Add(menuIcon);
        menuIcon.Visibility = Visibility.Collapsed;
        DpiChanged += (_, _) => displayChanged = true;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) | NoActivate | Transparent | ToolWindow);
            // Move first so the final size uses the monitor's DPI.
            SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, 1, 1, NoFocus);
            var dpi = VisualTreeHelper.GetDpi(this);
            Width = bounds.Width / dpi.DpiScaleX;
            Height = bounds.Height / dpi.DpiScaleY;
            SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, NoFocus);
            ((HwndSource)PresentationSource.FromVisual(this)).AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool handled) =>
            {
                if (message == 0x007E) displayChanged = true; // WM_DISPLAYCHANGE
                return IntPtr.Zero;
            });
        };
    }

    private static System.Drawing.Rectangle LayerBounds(IEnumerable<Rect> boxes, bool liftsSign = false) =>
        FlightLayerBounds.Of(boxes.Select(r => System.Drawing.Rectangle.FromLTRB(
            (int)Math.Floor(r.Left), (int)Math.Floor(r.Top), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom))).ToArray(),
            Native.FlightMonitors(), liftsSign);

    private async Task RenderFrames(double seconds, Action<double> draw)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = Stopwatch.StartNew();
        var screen = Screen;
        void Tick(object? sender, EventArgs e)
        {
            if (completion.Task.IsCompleted) return;
            try
            {
                if (displayChanged || screen != Screen || !RayMotion.Current.Allows(RayRole.Morph))
                {
                    completion.TrySetResult();
                    return;
                }
                var t = Math.Min(1, watch.Elapsed.TotalSeconds / seconds);
                draw(t);
                if (t >= 1) completion.TrySetResult();
            }
            catch (Exception error) { completion.TrySetException(error); }
        }
        void Finish(object? sender, EventArgs e) => completion.TrySetResult();
        CompositionTarget.Rendering += Tick;
        Closed += Finish;
        try { await completion.Task; }
        finally
        {
            CompositionTarget.Rendering -= Tick;
            Closed -= Finish;
        }
    }

    internal static Rect? ScreenBounds(FrameworkElement element) => element.IsVisible && PresentationSource.FromVisual(element) != null
        ? new Rect(element.PointToScreen(new Point()), element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight))) : null;

    internal static Rect? RingBounds(FrameworkElement ring)
    {
        if (ScreenBounds(ring) is not { } bounds) return null;
        var size = Math.Min(bounds.Width, bounds.Height);
        return new Rect(bounds.X + (bounds.Width - size) / 2, bounds.Y + (bounds.Height - size) / 2, size, size);
    }

    internal static ImageSource? CaptureElement(FrameworkElement content)
    {
        var dpi = VisualTreeHelper.GetDpi(content);
        var width = (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) return null;
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(content);
        bitmap.Freeze();
        return bitmap;
    }

    internal static async Task Gather(IReadOnlyList<(Rect Bounds, ImageSource Image)> rings, FrameworkElement target)
    {
        if (rings.Count == 0 || RingBounds(target) is not { } destination || !RayMotion.Current.Allows(RayRole.Morph)) return;
        var bounds = LayerBounds(rings.Select(r => r.Bounds).Append(destination));
        if (bounds.IsEmpty) return;
        var layer = new DesktopFlight(bounds);
        layer.panel.Visibility = layer.daisy.Visibility = Visibility.Collapsed;
        var images = rings.Select(r => new Image { Source = r.Image, Stretch = Stretch.Fill }).ToArray();
        foreach (var image in images) layer.canvas.Children.Add(image);
        target.Opacity = 0;
        try
        {
            layer.Show();
            layer.displayChanged = false;
            var end = layer.LocalBox(destination);
            var starts = rings.Select(r => layer.LocalBox(r.Bounds)).ToArray();
            for (var i = 0; i < images.Length; i++) SizeForFlight(images[i], starts[i]);
            void Draw(double t)
            {
                for (var i = 0; i < images.Length; i++)
                {
                    Place(images[i], CallFinaleMotion.Gather(starts[i], end, t));
                    images[i].Opacity = CallFinaleMotion.Fade(t);
                }
                target.Opacity = 1 - CallFinaleMotion.Fade(t);
            }
            Draw(0);
            await layer.RenderFrames(GatherSeconds, Draw);
        }
        finally { target.Opacity = 1; layer.Close(); }
    }

    private FlightBox LocalBox(Rect rect) => Box(new Rect(PointFromScreen(rect.TopLeft), PointFromScreen(rect.BottomRight)));

    internal static ImageSource? Capture(Window window, FrameworkElement sign)
    {
        if (!RayMotion.Current.Allows(RayRole.Morph) || window.Content is not FrameworkElement content) return null;
        var opacity = sign.Opacity;
        sign.Opacity = 0;
        try { return CaptureElement(content); }
        finally { sign.Opacity = opacity; }
    }

    internal static async Task Play(Rect? row, Rect? window, Rect? targetSign = null, ImageSource? preview = null,
        bool reverse = false, RaySignState? state = null, MenuIcon? icon = null, Rect? sourceSign = null, bool savedRing = false, bool panelOnly = false)
    {
        if (row == null || window == null || !RayMotion.Current.Allows(RayRole.Morph)) return;
        var bounds = LayerBounds([row.Value, window.Value, targetSign ?? window.Value, sourceSign ?? row.Value], !panelOnly);
        if (bounds.IsEmpty) return;
        if (active != null) active.displayChanged = true;
        var layer = active = new DesktopFlight(bounds);
        if (preview != null) layer.panel.Background = new ImageBrush(preview) { Stretch = Stretch.Fill };
        if (panelOnly) layer.daisy.Visibility = Visibility.Collapsed;
        if (savedRing) layer.daisy.State = new() { Progress = 1 };
        else if (state != null) layer.daisy.State = state;
        if (icon is { } menu)
        {
            layer.menuIcon.Icon = menu;
            layer.menuIcon.Visibility = Visibility.Visible;
            layer.daisy.Visibility = Visibility.Collapsed;
        }
        try
        {
            layer.Show();
            layer.displayChanged = false;
            if (savedRing && state != null) layer.daisy.State = state;
            var from = new Rect(layer.PointFromScreen(row.Value.TopLeft), layer.PointFromScreen(row.Value.BottomRight));
            var to = new Rect(layer.PointFromScreen(window.Value.TopLeft), layer.PointFromScreen(window.Value.BottomRight));
            var target = targetSign is { } sign
                ? new Rect(layer.PointFromScreen(sign.TopLeft), layer.PointFromScreen(sign.BottomRight))
                : new Rect(to.X + 16, to.Y + 10, 32, 32);
            var origin = sourceSign is { } source
                ? new Rect(layer.PointFromScreen(source.TopLeft), layer.PointFromScreen(source.BottomRight)) : from;
            SizeForFlight(layer.panel, Box(to));
            SizeForFlight(layer.daisy, Box(target));
            SizeForFlight(layer.menuIcon, Box(target));
            void Draw(double t)
            {
                layer.Draw(from, to, target, origin, reverse ? 1 - t : t);
                if (savedRing)
                {
                    layer.daisy.FlightRays = (Box(from), Box(to), Box(target), t);
                    layer.daisy.InvalidateVisual();
                }
            }
            Draw(0);
            await layer.RenderFrames(PlaySeconds, Draw);
        }
        finally { if (active == layer) active = null; layer.Close(); }
    }

    internal static MenuIconView? MenuSign(DependencyObject element)
    {
        if (element is MenuIconView icon) return icon;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (MenuSign(VisualTreeHelper.GetChild(element, i)) is { } child) return child;
        return null;
    }

    internal static Rect? TrayBounds(System.Drawing.Rectangle? rect) => rect is { Width: > 0, Height: > 0 } r
        ? new Rect(r.X, r.Y, r.Width, r.Height) : null;

    internal static async Task Arrive(Window window, FrameworkElement sign, Rect? from, MenuIcon? icon = null,
        Rect? sourceSign = null, Action? open = null)
    {
        if (from == null || !RayMotion.Current.Allows(RayRole.Morph))
        {
            open?.Invoke();
            return;
        }
        var opacity = window.Opacity;
        var hit = window.IsHitTestVisible;
        window.Opacity = 0;
        window.IsHitTestVisible = false;
        try
        {
            open?.Invoke();
            window.UpdateLayout();
            var bounds = ScreenBounds(window);
            var target = ScreenBounds(sign);
            var preview = Capture(window, sign);
            await Play(from, bounds, target, preview, icon: icon, sourceSign: sourceSign);
        }
        finally { window.Opacity = opacity; window.IsHitTestVisible = hit; }
    }

    internal static async Task Depart(Window window, FrameworkElement sign, Rect? to)
    {
        if (to == null || !RayMotion.Current.Allows(RayRole.Morph)) { window.Hide(); return; }
        var bounds = ScreenBounds(window);
        var target = ScreenBounds(sign);
        var preview = Capture(window, sign);
        window.Hide();
        await Play(to, bounds, target, preview, reverse: true);
    }

    private void Draw(Rect from, Rect to, Rect target, Rect origin, double progress)
    {
        var source = menuIcon.Visibility == Visibility.Visible ? FlightMotion.IconIn(Box(origin)) : Box(origin);
        var frame = FlightMotion.At(Box(from), Box(to), Box(target), progress, source);
        Place(panel, frame.Window);
        panel.Opacity = frame.WindowOpacity;
        Place(daisy, frame.Sign);
        Place(menuIcon, frame.Sign);
        menuIcon.Morph = FlightMotion.MenuMorph(progress);
    }

    private static (double, double, double, double) Screen => (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
        SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);

    private static FlightBox Box(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private static void SizeForFlight(FrameworkElement element, FlightBox box)
    {
        element.Width = Math.Max(1, box.Width);
        element.Height = Math.Max(1, box.Height);
        element.RenderTransform = new TransformGroup { Children = [new ScaleTransform(), new TranslateTransform()] };
    }

    private static void Place(FrameworkElement element, FlightBox box)
    {
        var transforms = ((TransformGroup)element.RenderTransform).Children;
        var scale = (ScaleTransform)transforms[0];
        scale.ScaleX = box.Width / element.Width;
        scale.ScaleY = box.Height / element.Height;
        var translate = (TranslateTransform)transforms[1];
        translate.X = box.X;
        translate.Y = box.Y;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}

internal static class FlightTargetRect
{
    internal static System.Windows.Rect? Choose(System.Windows.Rect? button, System.Windows.Rect? tray) =>
        button is { Width: > 0, Height: > 0 } ? button : tray;
}
