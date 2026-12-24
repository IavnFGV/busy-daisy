using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    private const double FrameCardWidth = 172, FrameCardHeight = 122;
    private const double FrameCardImageWidth = 160, FrameCardImageHeight = 90;
    private IReadOnlyList<RecordingFrame>? frameList;
    private string? frameFolder;
    private ImageSource? framePicture;
    private string? framePictureKey, frameLoadingKey;
    private int frameSerial;
    private bool framePointerOn, frameKeyboardOn, frameHeld;
    private Point framePointerAt, frameCardAnchor;
    private double framePointerTime, frameCardTime;
    private FramePreviewAdorner? frameCard;
    private AdornerLayer? frameCardLayer;

    internal void UseFrames(IReadOnlyList<RecordingFrame>? frames, string? folder)
    {
        if (ReferenceEquals(frameList, frames) && string.Equals(frameFolder, folder, StringComparison.OrdinalIgnoreCase)) return;
        frameList = frames;
        frameFolder = folder;
        frameSerial++;
        frameLoadingKey = null;
        framePictureKey = null;
        framePicture = null;
        HideFrameCard();
        RefreshFrameCard();
    }

    internal double TimeX(double time) => Left + Span * ScaleFraction(time);

    private void RefreshFrameTheme()
    {
        InvalidateVisual();
        if (frameCard != null && framePicture != null) frameCard.InvalidateVisual();
    }

    internal bool FrameCardReady => framePicture != null && frameCard != null;

    internal void ShowPointerFrame(Point at, double time)
    {
        if (SignMenuOpen || Ctrl || zoomFrozen || zoomDragging || frameHeld)
        {
            HidePointerFrame();
            return;
        }
        framePointerOn = true;
        framePointerAt = at;
        framePointerTime = time;
        RefreshFrameCard();
    }

    internal void HidePointerFrame()
    {
        var changed = framePointerOn;
        framePointerOn = false;
        if (changed || frameCard != null) RefreshFrameCard();
    }

    internal void ShowKeyboardFrame()
    {
        frameKeyboardOn = true;
        RefreshFrameCard();
    }

    internal void HideKeyboardFrame()
    {
        if (!frameKeyboardOn) return;
        frameKeyboardOn = false;
        RefreshFrameCard();
    }

    internal void RefreshKeyboardFrame()
    {
        if (frameKeyboardOn) RefreshFrameCard();
    }

    internal void HoldFrame(bool hold)
    {
        if (frameHeld == hold) return;
        frameHeld = hold;
        RefreshFrameCard();
    }

    internal void HideAllFrames()
    {
        framePointerOn = frameKeyboardOn = false;
        frameSerial++;
        frameLoadingKey = null;
        HideFrameCard();
    }

    internal void ShowPointerFrameForShot(Point at, double time)
    {
        framePointerOn = true;
        framePointerAt = at;
        framePointerTime = time;
        RefreshFrameCard();
    }

    internal void HideFrameForShot()
    {
        framePointerOn = frameKeyboardOn = false;
        RefreshFrameCard();
    }

    private bool FrameCardAllowed =>
        IsLoaded && IsVisible && frameList is { Count: > 0 } && !string.IsNullOrWhiteSpace(frameFolder)
        && !frameHeld && !zoomDragging && !SignMenuOpen && !Ctrl && !zoomFrozen
        && signTip?.IsOpen != true;

    private bool TryFrameTarget(out Point anchor, out double time)
    {
        if (framePointerOn)
        {
            anchor = framePointerAt;
            time = framePointerTime;
            return true;
        }
        if (frameKeyboardOn)
        {
            time = Math.Clamp(PlaybackTime, 0, Math.Max(0, model.Duration));
            anchor = new Point(TimeX(time), Ground);
            return true;
        }
        anchor = default;
        time = 0;
        return false;
    }

    internal void RefreshFrameCard()
    {
        if (!FrameCardAllowed || !TryFrameTarget(out var anchor, out var time))
        {
            HideFrameCard();
            return;
        }
        if (FramePlan.Nearest(frameList, time) is not { } frame || string.IsNullOrWhiteSpace(frame.File))
        {
            HideFrameCard();
            return;
        }
        var folder = frameFolder!;
        var key = folder + "\n" + frame.File;
        if (key == framePictureKey)
        {
            if (framePicture == null)
            {
                HideFrameCard();
                return;
            }
            PlaceFrameCard(anchor, time);
            return;
        }
        if (key == frameLoadingKey)
        {
            HideFrameCard();
            return;
        }
        HideFrameCard();
        frameLoadingKey = key;
        var serial = ++frameSerial;
        _ = LoadFrameAsync(serial, key, folder, frame);
    }

    private async Task LoadFrameAsync(int serial, string key, string folder, RecordingFrame frame)
    {
        ImageSource? picture;
        try { picture = await FrameCache.Shared.Load(folder, frame); }
        catch (Exception error) when (error is not OutOfMemoryException) { picture = null; }
        if (serial != frameSerial) return;
        frameLoadingKey = null;
        framePictureKey = key;
        framePicture = picture;
        if (picture == null)
        {
            HideFrameCard();
            return;
        }
        RefreshFrameCard();
    }

    private void PlaceFrameCard(Point anchor, double time)
    {
        if (framePicture == null)
        {
            HideFrameCard();
            return;
        }
        frameCardAnchor = anchor;
        frameCardTime = time;
        if (frameCard == null)
        {
            frameCardLayer = AdornerLayer.GetAdornerLayer(this);
            if (frameCardLayer == null) return;
            frameCard = new FramePreviewAdorner(this);
            frameCardLayer.Add(frameCard);
        }
        frameCard.InvalidateVisual();
    }

    private void HideFrameCard()
    {
        if (frameCard != null && frameCardLayer != null) frameCardLayer.Remove(frameCard);
        frameCard = null;
        frameCardLayer = null;
    }

    private Rect FrameCardRect()
    {
        var window = Window.GetWindow(this);
        var content = window?.Content as FrameworkElement ?? window;
        double left = 0, top = -400, right = Math.Max(1, ActualWidth), bottom = Math.Max(1, ActualHeight) + 400;
        if (content != null && content.ActualWidth > 0 && content.ActualHeight > 0 && content.IsAncestorOf(this))
        {
            var origin = content.TranslatePoint(new Point(0, 0), this);
            left = origin.X;
            top = origin.Y;
            right = origin.X + content.ActualWidth;
            bottom = origin.Y + content.ActualHeight;
        }
        var x = FramePlan.CardLeft(frameCardAnchor.X, FrameCardWidth, left, right);
        double? clear = CurrentZoom != null && !Fish ? LoupeBounds.Top : null;
        var y = FramePlan.CardTop(frameCardAnchor.Y, FrameCardHeight, top, bottom, 10, clear);
        return new Rect(x, y, FrameCardWidth, FrameCardHeight);
    }

    private sealed class FramePreviewAdorner : Adorner
    {
        private readonly GardenStrip owner;

        public FramePreviewAdorner(GardenStrip owner) : base(owner)
        {
            this.owner = owner;
            IsHitTestVisible = false;
        }

        protected override HitTestResult? HitTestCore(PointHitTestParameters hit) => null;

        protected override void OnRender(DrawingContext dc)
        {
            if (owner.framePicture is not { } picture) return;
            var box = owner.FrameCardRect();
            owner.ReadTheme();
            var card = (Brush)owner.FindResource("Raised");
            var pen = new Pen((Brush)owner.FindResource("Line"), 1);
            if (pen.CanFreeze) pen.Freeze();
            dc.DrawRoundedRectangle(card, pen, box, 9, 9);
            var image = new Rect(box.Left + 6, box.Top + 6, FrameCardImageWidth, FrameCardImageHeight);
            dc.PushClip(new RectangleGeometry(image, 6, 6));
            dc.DrawRectangle((Brush)owner.FindResource("Surface"), null, image);
            var fit = FramePlan.Fit(picture.Width, picture.Height, image.Width, image.Height);
            dc.DrawImage(picture, new Rect(image.Left + fit.X, image.Top + fit.Y, fit.Width, fit.Height));
            dc.Pop();
            var label = new FormattedText(CallTime.Format(owner.frameCardTime), CultureInfo.GetCultureInfo("ru-RU"),
                FlowDirection.LeftToRight, new Typeface(BusyGarden.Wpf.Fonts.Text, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13, owner.Ink, VisualTreeHelper.GetDpi(owner).PixelsPerDip);
            dc.DrawText(label, new Point(box.Left + (box.Width - label.Width) / 2,
                box.Top + 6 + FrameCardImageHeight + (box.Height - 6 - FrameCardImageHeight - label.Height) / 2));
        }
    }
}
