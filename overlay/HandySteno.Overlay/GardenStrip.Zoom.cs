using System.Diagnostics;
using System.Windows.Controls.Primitives;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;
using HandySteno.Motion;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    private Window? zoomOwner;
    private ZoomAdorner? zoomPicture;
    private AdornerLayer? zoomLayer;
    private double? zoomCenter;
    private double zoomWindow = ScaleZoom.DefaultWindow, cursorTime;
    private GardenMark? pressedSign;
    private bool zoomFrozen, zoomDragging, escapeZoom, enteredLoupe, zoomAnimating;
    private double zoomMotion = 1, zoomStarted, dragTime;
    private readonly List<(GardenMark Mark, Rect Bounds)> loupeHits = [];
    internal event Action? ZoomChanged;
    internal Action<double>? ZoomSeek { get; set; }
    internal Action<double>? ZoomPreview { get; set; }
    private double playbackTime;
    internal double PlaybackTime
    {
        get => playbackTime;
        set
        {
            if (playbackTime == value) return;
            playbackTime = value;
            MowTo(X(value));
        }
    }
    /// <summary>The part of the strip that is seen when a long recording is wider than the window (#149).</summary>
    internal Func<(double From, double To)>? Room { get; set; }
    private (double From, double To) Seen => Room?.Invoke() is { } room && room.To > room.From ? (Math.Max(0, room.From), Math.Min(ActualWidth, room.To)) : (0, ActualWidth);
    private bool Widened => Seen is var seen && seen.To - seen.From < ActualWidth - 1;
    // The scale that spreads apart would push the wanted place out of the window.
    private bool Fish => !Widened && (Application.Current as App)?.Options.ScaleZoomMode == "fisheye";
    private ScaleZoom? CurrentZoom => zoomCenter is double center && model.Duration > 0 ? new(model.Duration, center, zoomWindow, zoomMotion) : null;
    internal bool Measured => model.Duration > 0;
    internal bool FishActive => Fish && CurrentZoom != null;
    internal double ScaleFraction(double time) => FishActive ? CurrentZoom!.Warp(time) : model.Duration > 0 ? Math.Clamp(time / model.Duration, 0, 1) : 0;
    internal static string FrozenZoomHint => Speech.Text("garden.the-picture-is-frozen");
    internal string ZoomHint => zoomFrozen ? FrozenZoomHint
        : Speech.Text("garden.hold-ctrl-to-pick");

    internal void ShowZoomForShot(double center, double seconds, bool frozen = true)
    {
        ResetZoom();
        zoomCenter = cursorTime = center;
        zoomWindow = ScaleZoom.ClampWindow(seconds);
        zoomFrozen = frozen;
        RefreshZoom();
    }

    internal Rect LoupeForShot => LoupeBounds;
    internal int SignCount => hits.Count;
    private Rect LoupeBounds
    {
        get
        {
            var (from, to) = Seen;
            double width = Math.Min(340, Math.Max(1, to - from - Left * 2));
            double x = Left + Span * (zoomCenter ?? 0) / Math.Max(double.Epsilon, model.Duration);
            double top = Embedded ? -182 : -156;
            if (zoomOwner != null) top = Math.Max(top, -TranslatePoint(new Point(), zoomOwner).Y + 4);
            return new Rect(Math.Clamp(x - width / 2, from + Left, Math.Max(from + Left, to - Left - width)), top, width, 130);
        }
    }

    private void ZoomVisibility(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) { ResetZoom(); HideAllFrames(); }
    }

    private void AttachZoom()
    {
        zoomOwner = Window.GetWindow(this);
        if (zoomOwner == null) return;
        zoomOwner.PreviewMouseMove += ZoomMove;
        zoomOwner.PreviewMouseDown += ZoomDown;
        zoomOwner.PreviewMouseUp += ZoomUp;
        zoomOwner.PreviewMouseWheel += ZoomWheel;
        zoomOwner.PreviewKeyDown += ZoomKeyDown;
        zoomOwner.PreviewKeyUp += ZoomKeyUp;
        zoomOwner.MouseLeave += ZoomLeave;
        zoomOwner.Deactivated += ZoomLeave;
        LostMouseCapture += ZoomCaptureLost;
        if (Application.Current is App app)
        {
            app.ScaleZoomChanged += ResetZoom;
            app.ThemeChanged += RefreshZoomPosition;
        }
    }

    private void DetachZoom()
    {
        if (zoomOwner == null) return;
        zoomOwner.PreviewMouseMove -= ZoomMove;
        zoomOwner.PreviewMouseDown -= ZoomDown;
        zoomOwner.PreviewMouseUp -= ZoomUp;
        zoomOwner.PreviewMouseWheel -= ZoomWheel;
        zoomOwner.PreviewKeyDown -= ZoomKeyDown;
        zoomOwner.PreviewKeyUp -= ZoomKeyUp;
        zoomOwner.MouseLeave -= ZoomLeave;
        zoomOwner.Deactivated -= ZoomLeave;
        LostMouseCapture -= ZoomCaptureLost;
        if (Application.Current is App app)
        {
            app.ScaleZoomChanged -= ResetZoom;
            app.ThemeChanged -= RefreshZoomPosition;
        }
        if (zoomDragging) { FinishZoomDrag(); ReleaseMouseCapture(); }
        ResetZoom();
        HideAllFrames();
        zoomOwner = null;
    }

    // Both the slider and the loupe can cover the strip, so show the sign tip explicitly.
    private ToolTip? signTip;

    private void ShowSignTip(GardenMark? mark)
    {
        if (mark == null) { if (signTip != null) signTip.IsOpen = false; return; }
        signTip ??= new ToolTip { Placement = PlacementMode.Mouse, PlacementTarget = this, IsHitTestVisible = false };
        var label = Label(mark);
        if (signTip.IsOpen && Equals(signTip.Content, label)) return;
        signTip.IsOpen = false;
        signTip.Content = label;
        signTip.IsOpen = true;
    }

    private bool OnScale(Point p) => IsVisible && model.Duration > 0 && p.X >= Seen.From && p.X <= Seen.To && p.Y >= 0 && p.Y <= ActualHeight;
    private bool OnLoupe(Point p) => !Fish && CurrentZoom != null && LoupeBounds.Contains(p);
    private bool Ctrl => (Keyboard.Modifiers & ModifierKeys.Control) != 0;
    private GardenMark? SignAt(Point p) => OnLoupe(p) ? loupeHits.LastOrDefault(h => h.Bounds.Contains(p)).Mark : Hit(p);
    private double TimeAt(Point p)
    {
        if (OnLoupe(p))
        {
            var box = LoupeBounds;
            return CurrentZoom!.LoupeTime((p.X - box.Left - 10) / Math.Max(1, box.Width - 20));
        }
        double f = Math.Clamp((p.X - Left) / Span, 0, 1);
        return FishActive ? CurrentZoom!.Unwarp(f) : f * model.Duration;
    }

    private void ZoomMove(object sender, MouseEventArgs e) => PointerMoved(e.GetPosition(this));

    internal void PointerMoved(Point p)
    {
        if (!IsVisible || SignMenuOpen) { HidePointerFrame(); return; }
        if (!Ctrl) escapeZoom = false;
        Blow(p);
        if (zoomDragging)
        {
            ShowSignTip(null);
            HidePointerFrame();
            dragTime = TimeAt(p);
            (ZoomPreview ?? ZoomSeek)?.Invoke(dragTime);
            return;
        }
        if (OnLoupe(p) && zoomFrozen)
        {
            enteredLoupe = true;
            cursorTime = TimeAt(p);
            ShowSignTip(loupeHits.LastOrDefault(h => h.Bounds.Contains(p)).Mark);
            HidePointerFrame();
            RefreshZoom();
            return;
        }
        if (enteredLoupe && !OnLoupe(p))
        {
            ResetZoom();
            escapeZoom = Ctrl;
        }
        if (!OnScale(p))
        {
            ShowSignTip(null);
            HidePointerFrame();
            // Keep the picture while crossing from the scale to the frozen loupe.
            if (zoomFrozen && !Fish && p.Y < 0 && p.Y >= LoupeBounds.Top && p.X >= LoupeBounds.Left && p.X <= LoupeBounds.Right) return;
            ResetZoom();
            return;
        }
        if (Mouse.LeftButton == MouseButtonState.Pressed) { ShowSignTip(null); HidePointerFrame(); return; }
        ShowSignTip(Hit(p));
        if (!zoomFrozen)
        {
            if (zoomCenter == null) BeginZoomMotion();
            zoomCenter = Math.Clamp((p.X - Left) / Span, 0, 1) * model.Duration;
            cursorTime = zoomCenter.Value;
            zoomFrozen = Ctrl && !escapeZoom;
            if (zoomFrozen) StopZoomMotion();
        }
        else cursorTime = TimeAt(p);
        RefreshZoom();
        if (zoomFrozen || Ctrl || Hit(p) != null || signTip?.IsOpen == true) HidePointerFrame();
        else ShowPointerFrame(p, TimeAt(p));
    }

    private void ZoomDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Left) HidePointerFrame();
        if (OnScale(p) || OnLoupe(p)) ShowSignTip(null);
        if (e.ChangedButton != MouseButton.Left || ZoomSeek == null || !OnScale(p) && !OnLoupe(p)) return;
        if (!FishActive && !OnLoupe(p) && Embedded && p.Y >= 77) return;
        if (OnLoupe(p) && !zoomFrozen) return;
        // A sign is a button: it opens the menu of its speaker when the mouse is released.
        pressedSign = SpeakerFeed != null || SpeakerPicked != null ? SignAt(p) : null;
        if (pressedSign != null) { e.Handled = true; return; }
        if (FishActive && OnScale(p) && CaptureMouse())
        {
            zoomDragging = true;
            StopZoomMotion(complete: false);
            dragTime = TimeAt(p);
            (ZoomPreview ?? ZoomSeek)(dragTime);
        }
        else ZoomSeek(TimeAt(p));
        e.Handled = true;
    }

    private void ZoomUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && zoomDragging)
        {
            dragTime = TimeAt(e.GetPosition(this));
            FinishZoomDrag();
            ReleaseMouseCapture();
            e.Handled = true;
        }
        var pressed = pressedSign;
        if (e.ChangedButton == MouseButton.Left) pressedSign = null;
        if (e.ChangedButton != MouseButton.Right && pressed == null) return;
        var p = e.GetPosition(this);
        if (!OnScale(p) && !(zoomFrozen && OnLoupe(p))) return;
        var mark = SignAt(p);
        if (pressed != null && mark?.Start != pressed.Start) return;
        if (mark != null)
        {
            ShowSignTip(null);
            HideFrameCard();
            if (!OnLoupe(p))
            {
                Focus();
                selectedSign = hits.FindIndex(h => h.Mark == mark);
            }
            OpenMenu(p, mark);
        }
        else
        {
            HideFrameCard();
            var menu = ContextMenus.Create(this, position: p);
            menu.Items.Add(new MenuItem { Header = Speech.Text("common.scale-zoom"), IsEnabled = false });
            foreach (var (mode, title) in new[] { ("loupe", Speech.Text("common.a-magnifier-above-the-scale")), ("fisheye", Speech.Text("common.the-scale-spreads-apart")) })
            {
                bool selected = Fish == (mode == "fisheye");
                var item = new MenuItem { Header = (selected ? "✓  " : "    ") + title, IsCheckable = true, IsChecked = selected };
                item.Click += (_, _) => (Application.Current as App)?.ChooseScaleZoom(mode);
                menu.Items.Add(item);
            }
            menu.Closed += (_, _) => ResetZoom();
            signMenu = menu;
            menu.Closed += (_, _) => signMenu = null;
            menu.IsOpen = true;
        }
        e.Handled = true;
    }

    private void ZoomWheel(object sender, MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        if (!Ctrl || !OnScale(p) && !OnLoupe(p)) return;
        e.Handled = true;
        if (zoomDragging) return;
        zoomWindow = ScaleZoom.Wheel(zoomWindow, e.Delta);
        if (zoomCenter == null && OnScale(p)) zoomCenter = cursorTime = TimeAt(p);
        if (!escapeZoom) zoomFrozen = true;
        StopZoomMotion();
        RefreshZoom();
    }

    private void ZoomKeyDown(object sender, KeyEventArgs e)
    {
        if (zoomCenter == null) return;
        if (e.Key is Key.LeftCtrl or Key.RightCtrl && !e.IsRepeat && !zoomDragging)
        {
            StopZoomMotion();
            zoomFrozen = true;
            HidePointerFrame();
            RefreshZoom();
        }
        if (e.Key == Key.Escape && !SignMenuOpen)
        {
            escapeZoom = Ctrl;
            ResetZoom();
            e.Handled = true;
        }
    }

    private void ZoomKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.LeftCtrl or Key.RightCtrl) || Ctrl || zoomDragging) return;
        escapeZoom = false;
        if (!SignMenuOpen)
        {
            ResetZoom();
            if (OnScale(Mouse.GetPosition(this)))
            {
                zoomCenter = TimeAt(Mouse.GetPosition(this));
                cursorTime = zoomCenter.Value;
                RefreshZoom();
            }
        }
    }

    private void ZoomCaptureLost(object sender, MouseEventArgs e)
    {
        if (zoomDragging) FinishZoomDrag();
    }

    private void FinishZoomDrag()
    {
        zoomDragging = false;
        ZoomSeek?.Invoke(dragTime);
        if (!Ctrl) zoomFrozen = false;
        StopZoomMotion();
        RefreshZoom();
    }

    private void ZoomLeave(object? sender, EventArgs e)
    {
        HidePointerFrame();
        if (!zoomDragging && !SignMenuOpen) ResetZoom();
    }

    internal void ResetZoom()
    {
        ShowSignTip(null);
        HidePointerFrame();
        if (zoomDragging) { FinishZoomDrag(); ReleaseMouseCapture(); }
        if (zoomCenter == null && zoomPicture == null) return;
        zoomCenter = null;
        zoomFrozen = enteredLoupe = false;
        StopZoomMotion();
        if (zoomPicture != null)
        {
            zoomLayer?.Remove(zoomPicture);
            zoomPicture = null;
        }
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    private void BeginZoomMotion()
    {
        if (!Animate || zoomAnimating) return;
        zoomMotion = 0;
        zoomStarted = Now;
        zoomAnimating = true;
        CompositionTarget.Rendering += ZoomFrame;
    }

    private void StopZoomMotion(bool complete = true)
    {
        if (complete) zoomMotion = 1;
        if (!zoomAnimating) return;
        zoomAnimating = false;
        CompositionTarget.Rendering -= ZoomFrame;
    }

    private void ZoomFrame(object? sender, EventArgs e)
    {
        zoomMotion = Ease((Now - zoomStarted) / HandySteno.Motion.MotionTimings.Seconds("zoom-in"));
        if (!Animate || zoomMotion >= 1) StopZoomMotion();
        RefreshZoom();
    }

    private void RefreshZoom()
    {
        if (CurrentZoom == null) return;
        if (!Fish && zoomPicture == null && AdornerLayer.GetAdornerLayer(this) is { } layer)
        {
            zoomLayer = layer;
            zoomPicture = new ZoomAdorner(this);
            layer.Add(zoomPicture);
        }
        if (zoomPicture != null)
        {
            zoomPicture.Opacity = zoomMotion;
            zoomPicture.InvalidateVisual();
        }
        if (Fish) InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    internal void RefreshZoomPosition()
    {
        if (FishActive) InvalidateVisual();
        if (zoomPicture != null)
        {
            zoomPicture.Opacity = zoomMotion;
            zoomPicture.InvalidateVisual();
        }
    }

    private void DrawZoomScale(DrawingContext dc, ScaleZoom zoom, Rect box, bool fish, List<(GardenMark Mark, Rect Bounds)> targets)
    {
        targets.Clear();
        double width = Math.Max(1, box.Width);
        double ground = box.Bottom;
        double Map(double t) => box.Left + width * (fish ? zoom.Warp(t) : zoom.LoupeFraction(t));
        double Size(double t) => fish ? zoom.SignSize(t) : zoom.LoupeSize;
        double hand = fish ? pointerX : Map(cursorTime);
        double knob = Map(PlaybackTime);
        double Air(double x) => Both(x, hand, knob, fish ? BreezeRadius : BreezeRadius * 1.4);
        EnsureLayout();
        // The blades of the scale at their own times, with more of them between where the zoom gives room.
        int bars = barPieces.Length;
        double Place(double fraction) => Map(fraction * model.Duration);
        int first = fish ? 0 : Math.Max(0, (int)(zoom.Start / model.Duration * bars));
        int last = fish ? bars - 1 : Math.Min(bars - 1, (int)(zoom.End / model.Duration * bars));
        Dictionary<double, SignFrame>? signs = ReadyVoice == null ? RibbonFrame.Signs.ToDictionary(s => s.Piece.StartS) : null;
        for (int bar = first; bar <= last; bar++)
        {
            double room = Place((bar + 1.0) / bars) - Place((double)bar / bars);
            if (!GrassPlan.Shown(bar, room)) continue;
            int split = GrassPlan.Split(room);
            for (int part = 0; part < split; part++)
            {
                double fraction = (bar + (part + .5) / split) / bars;
                double x = Place(fraction);
                int index = PeakAt(fraction);
                if (x < box.Left || x > box.Right || index >= model.Received) continue;
                double t = fraction * model.Duration;
                var brush = signs != null ? BarBrush(bar, ready, signs) : ColorFor(split == 1 ? barVoices[bar] : ReadyVoice!(t));
                double magnification = Math.Min(1.6, Size(t));
                double tip = model.Peak(index) * 20 * magnification;
                Grow(dc, brush, x, ground, tip, Lean(bar + part - split / 2, tip) * magnification, Air(x), magnification, knob - x);
            }
        }
        if (!showSpeakers) return;
        double reached = gardener;
        var planted = model.Pieces.Where(p => p.StartS <= reached).ToArray();
        double from = fish ? 0 : Math.Max(0, zoom.Start), to = fish ? model.Duration : Math.Min(model.Duration, zoom.End);
        var closer = GardenLayout.Place(planted, width, 13, t => Map(t) - box.Left, Size, from, to);
        // The fisheye leaves the rest of the scale as it is, with the signs that stepped aside.
        var zoomMarks = GardenLayout.Zoomed(marks.Where(m => m.Start <= reached).ToArray(), closer, 13, t => Map(t) - box.Left, Size, from, to,
            m => fish ? m.X - Span * m.Start / model.Duration : 0);
        foreach (var (mark, row) in zoomMarks)
        {
            double x = box.Left + mark.X;
            double size = Size(mark.Start);
            // Signs of the scale keep its heights and rise with their size; the ones seen only here sit on the tops of the grass.
            double y = ground - (row == GardenRow.New ? Math.Min(45, GrassTop(mark.Start, size) + 7 * size)
                : Ground + 13 - SignY(row == GardenRow.Daisy ? 1 : 0) + (size - 1) * 8);
            DrawStanding(dc, mark, x, ground, y, size, 1, Air(x));
            targets.Add((mark, new Rect(x - 9 * size, y - 9 * size, 18 * size, 18 * size)));
        }
    }

    /// <summary>The tallest blade beside a sign, so that its head is not lost in the grass.</summary>
    private double GrassTop(double time, double size)
    {
        double around = 5 * size / Math.Max(1, CurrentZoom is { } zoom ? Fish ? Span * zoom.Stretch(time) : LoupeBounds.Width * model.Duration / zoom.Window : Span);
        return Enumerable.Range(-2, 5).Max(i => model.Peak(PeakAt(time / model.Duration + i * around / 2))) * 20 * Math.Min(1.6, size);
    }

    private void DrawFish(DrawingContext dc, ScaleZoom zoom)
    {
        DrawZoomScale(dc, zoom, new Rect(Left, 22, Span, 87), true, hits);
        double x = Left + Span * zoom.Warp(cursorTime);
        dc.PushOpacity(.55);
        Line(dc, Muted, .8, new(x, Ground - 6), new(x, Ground + 30));
        dc.Pop();
        if (!Embedded) DrawZoomTip(dc, Left + Span * zoom.Warp(PlaybackTime), 130);
        Text(dc, CallTime.Format(cursorTime), Math.Clamp(x - 20, Left, Math.Max(Left, ActualWidth - 60)), 2, 12);
    }

    private void DrawZoomTip(DrawingContext dc, double x, double bottom)
    {
        var tip = new StreamGeometry();
        using (var ctx = tip.Open())
        {
            ctx.BeginFigure(new(x - 5, bottom), true, true);
            ctx.LineTo(new(x, bottom - 7), true, false);
            ctx.LineTo(new(x + 5, bottom), true, false);
        }
        dc.DrawGeometry(Accent, null, tip);
    }

    private sealed class ZoomAdorner(GardenStrip owner) : Adorner(owner)
    {
        protected override HitTestResult? HitTestCore(PointHitTestParameters hit) =>
            owner.zoomFrozen && owner.LoupeBounds.Contains(hit.HitPoint) ? new PointHitTestResult(this, hit.HitPoint) : null;

        protected override void OnRender(DrawingContext dc)
        {
            long since = BreezeBench.Current == null ? 0 : Stopwatch.GetTimestamp();
            Paint(dc);
            BreezeBench.Current?.Painted(since);
        }

        private void Paint(DrawingContext dc)
        {
            if (owner.CurrentZoom is not { } zoom || owner.Fish) return;
            owner.ReadTheme();
            var box = owner.LoupeBounds;
            var edge = owner.zoomFrozen ? owner.Accent : (Brush)owner.FindResource("Line");
            double x = Left + owner.Span * zoom.Center / zoom.Duration;
            var dash = new Pen(owner.zoomFrozen ? owner.Accent : owner.Muted, 1) { DashStyle = DashStyles.Dash };
            dc.DrawLine(dash, new Point(x, box.Bottom), new Point(x, Ground - 26));
            dc.DrawRoundedRectangle((Brush)owner.FindResource("Raised"), Pen(edge, owner.zoomFrozen ? 1.5 : 1), box, 7, 7);
            dc.PushClip(new RectangleGeometry(box));
            var scale = new Rect(box.Left + 10, box.Top + 22, Math.Max(1, box.Width - 20), 83);
            owner.DrawZoomScale(dc, zoom, scale, false, owner.loupeHits);
            double cursor = scale.Left + scale.Width * zoom.LoupeFraction(owner.cursorTime);
            Line(dc, owner.Ink, .7, new(cursor, box.Top + 20), new(cursor, scale.Bottom));
            owner.Text(dc, CallTime.Format(owner.cursorTime), Math.Clamp(cursor - 20, box.Left + 5, box.Right - 48), box.Top + 4, 12);
            owner.Text(dc, CallTime.Format(Math.Max(0, zoom.Start)), scale.Left, box.Bottom - 19, 11, owner.Muted);
            owner.Text(dc, CallTime.Format(Math.Min(zoom.Duration, zoom.End)), box.Right - 48, box.Bottom - 19, 11, owner.Muted);
            if (owner.PlaybackTime >= zoom.Start && owner.PlaybackTime <= zoom.End)
            {
                double px = scale.Left + scale.Width * zoom.LoupeFraction(owner.PlaybackTime);
                owner.DrawZoomTip(dc, px, box.Bottom - 3);
            }
            dc.Pop();
        }
    }
}
