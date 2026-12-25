using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>The whole long recording in a thin strip, with a frame around the part the scale below shows (#149).</summary>
public sealed class TimelineOverview : FrameworkElement
{
    private const double Side = 13, Grip = 7;
    private enum Drag { None, Frame, Start, End, New }
    private Drag drag;
    private double grabbed, begun;
    private double position;
    private IReadOnlyList<double> peaks = [];

    internal TimelineView View { get; } = new();
    /// <summary>A person or the played place has changed the shown part.</summary>
    internal event Action? Changed;

    public TimelineOverview()
    {
        Height = 22;
        Focusable = true;
        GotKeyboardFocus += (_, _) => InvalidateVisual();
        LostKeyboardFocus += (_, _) => InvalidateVisual();
        LostMouseCapture += (_, _) => drag = Drag.None;
        Loaded += (_, _) => { if (Application.Current is App app) app.ThemeChanged += InvalidateVisual; };
        Unloaded += (_, _) => { if (Application.Current is App app) app.ThemeChanged -= InvalidateVisual; };
    }

    internal IReadOnlyList<double> Peaks { set { if (ReferenceEquals(peaks, value)) return; peaks = value; InvalidateVisual(); } }
    internal double Position
    {
        set
        {
            double before = position;
            position = value;
            if (Math.Abs(X(before) - X(value)) >= .5) InvalidateVisual();
            if (drag == Drag.None && View.Follow(before, value)) Tell();
        }
    }

    internal void Tell() { InvalidateVisual(); Changed?.Invoke(); }

    private double Span => Math.Max(1, ActualWidth - Side * 2);
    private double X(double time) => Side + Span * (View.Duration > 0 ? Math.Clamp(time / View.Duration, 0, 1) : 0);
    private double Time(double x) => (x - Side) / Span * View.Duration;

    private Drag At(double x)
    {
        double from = X(View.From), to = X(View.To);
        if (Math.Abs(x - from) <= Grip && Math.Abs(x - from) <= Math.Abs(x - to)) return Drag.Start;
        if (Math.Abs(x - to) <= Grip) return Drag.End;
        // Nothing to move while the whole recording is shown: a drag marks the wanted part.
        return !View.Whole && x > from && x < to ? Drag.Frame : Drag.New;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        Focus();
        if (e.ClickCount == 2) { ReleaseMouseCapture(); View.ShowWhole(); Tell(); return; }
        double x = e.GetPosition(this).X;
        drag = At(x);
        grabbed = Time(x) - View.From;
        begun = x;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X;
        if (drag == Drag.None)
        {
            Cursor = At(x) switch { Drag.Start or Drag.End => Cursors.SizeWE, Drag.Frame => Cursors.Hand, _ => Cursors.Cross };
            return;
        }
        if (drag == Drag.New && Math.Abs(x - begun) < 4) return;
        if (drag == Drag.Frame) View.MoveTo(Time(x) - grabbed);
        else if (drag == Drag.New) View.Show(Time(begun), Time(x));
        else View.Stretch(drag == Drag.Start, Time(x));
        Tell();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        double x = e.GetPosition(this).X;
        // A click beside the frame brings it there.
        if (drag == Drag.New && !View.Whole && Math.Abs(x - begun) < 4) { View.MoveTo(Time(x) - View.Length / 2); Tell(); }
        drag = Drag.None;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        View.Zoom(Math.Clamp(Time(e.GetPosition(this).X), 0, View.Duration), Math.Pow(.8, e.Delta / 120.0));
        Tell();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        double middle = position >= View.From && position <= View.To ? position : View.From + View.Length / 2;
        switch (e.Key)
        {
            case Key.Left: View.MoveTo(View.From - View.Length / 10); break;
            case Key.Right: View.MoveTo(View.From + View.Length / 10); break;
            case Key.Home: View.MoveTo(0); break;
            case Key.End: View.MoveTo(View.Duration); break;
            case Key.Up or Key.Add or Key.OemPlus: View.Zoom(middle, .8); break;
            case Key.Down or Key.Subtract or Key.OemMinus: View.Zoom(middle, 1.25); break;
            case Key.D0 or Key.NumPad0: View.ShowWhole(); break;
            case Key.Escape when !View.Whole: View.ShowWhole(); break;
            default: base.OnKeyDown(e); return;
        }
        Tell();
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (View.Duration <= 0) return;
        Brush Named(string key) => (Brush)FindResource(key);
        double top = 3, height = ActualHeight - 6;
        double from = X(View.From), to = X(View.To);
        var frame = new Rect(from, top, Math.Max(1, to - from), height);
        dc.DrawRoundedRectangle(Named("Raised"), null, frame, 4, 4);
        int bars = Math.Max(1, (int)(Span / 3));
        double loudest = peaks.Count > 0 ? Math.Max(.001, peaks.Max()) : 1;
        for (int i = 0; i < bars && peaks.Count > 0; i++)
        {
            double x = Side + Span * (i + .5) / bars, tall = Math.Max(1, (height - 6) * peaks[Math.Min(peaks.Count - 1, (int)((i + .5) / bars * peaks.Count))] / loudest);
            dc.PushOpacity(x >= from && x <= to ? 1 : .45);
            dc.DrawRectangle(Named("Muted"), null, new Rect(x - .75, ActualHeight / 2 - tall / 2, 1.5, tall));
            dc.Pop();
        }
        dc.DrawRectangle(Named("Accent"), null, new Rect(X(position) - .75, top, 1.5, height));
        dc.DrawRoundedRectangle(null, new Pen(Named(IsKeyboardFocused ? "Ink" : "Accent"), 1.5), frame, 4, 4);
        foreach (double x in new[] { from, to })
            dc.DrawRoundedRectangle(Named("Accent"), null, new Rect(x - 2, ActualHeight / 2 - 4, 4, 8), 2, 2);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(TimelineOverview owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetNameCore() => Speech.Text("player.overview");
        protected override string GetItemStatusCore() => $"{CallTime.Format(owner.View.From)} – {CallTime.Format(owner.View.To)}";
        protected override string GetHelpTextCore() => Speech.Text("player.overview-help");
    }
}
