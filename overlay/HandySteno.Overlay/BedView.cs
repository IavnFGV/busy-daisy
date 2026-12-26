using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Draws the bed of one reply, or the grass over a draft. Takes the room that is left and asks for none.</summary>
public sealed class BedView : FrameworkElement
{
    private const double Edge = 6, Step = 4, Reach = 12;
    private readonly List<(double X, Doubt Doubt)> daisies = [];
    private Doubt? lit;

    internal FeedView? Owner { get; set; }
    internal DraftBed? Draft { get; set; }
    /// <summary>The draft of one's own words stands at the right edge.</summary>
    public bool FromRight { get; set; }

    internal event Action<BedView, Doubt?>? Lit;
    internal event Action<BedView, Doubt>? Chosen;

    public BedView()
    {
        SnapsToDevicePixels = false;
        DataContextChanged += (_, _) => { Light(null); InvalidateVisual(); };
    }

    // The words decide how wide the reply is, so nothing moves when the bed goes.
    protected override Size MeasureOverride(Size available) => default;

    private Brush Colour(string key) => (Brush)FindResource(key);

    private static Pen Stroke(Brush brush, double width)
    {
        var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    protected override void OnRender(DrawingContext dc)
    {
        daisies.Clear();
        if (Draft != null) DrawDraft(dc, Draft);
        else if (Owner != null && DataContext is FeedRow row) DrawRow(dc, row, Owner);
    }

    private static double Blade(int blade) => .8 + .35 * Math.Sin(blade * 2.4);

    private void DrawDraft(DrawingContext dc, DraftBed draft)
    {
        if (Owner is not { } owner || draft.Words == 0) return;
        var (now, length) = (owner.Now, Math.Min(draft.Words * PhraseBed.WordWidth, ActualWidth - 4));
        var pen = Stroke(Colour("Muted"), 1.4);
        dc.PushOpacity(.6);
        for (var (x, i) = (0.0, 0); x <= length; x += Step, i++)
        {
            var at = FromRight ? ActualWidth - 2 - x : 2 + x;
            var height = 5 * Blade(i) * draft.Grown((int)(x / PhraseBed.WordWidth), now);
            if (height > .5) dc.DrawLine(pen, new(at, ActualHeight - 1), new(at, ActualHeight - 1 - height));
        }
        dc.Pop();
    }

    private void DrawRow(DrawingContext dc, FeedRow row, FeedView owner)
    {
        var words = PhraseBed.Count(row.Part.Text);
        var length = Math.Min(words * PhraseBed.WordWidth, ActualWidth - 2 * Edge - 8);
        if (words < PhraseBed.LongWords || length < 40) return;
        var doubts = row.Part.Doubts ?? [];
        var bed = owner.BedOf(row);
        if (bed == null && doubts.Count == 0) return;
        bed ??= PhraseBed.Settled(row.Part.Text);
        bed.Length = length;
        var now = owner.Now;
        var stays = bed.Stays(doubts.Count, now);
        if (stays <= 0) return;

        double ground = ActualHeight - 2, mown = bed.Mown(now), runner = Edge - 8 + (length + 16) * mown;
        var grass = Stroke(Colour("Muted"), 1.4);
        dc.PushOpacity(.6 * stays);
        for (var (x, i) = (0.0, 0); x <= length; x += Step, i++)
        {
            var at = Edge + x;
            var cut = mown >= 1 || mown > 0 && runner + 8 > at;
            var height = cut ? 2 : (5 + 4 * bed.Grown(now)) * Blade(i);
            dc.DrawLine(grass, new(at, ground), new(at, ground - height));
            // The cut top flies up and back.
            if (!cut || mown >= 1 || i % 2 == 0) continue;
            var p = (runner + 8 - at) / 36;
            if (p >= 1) continue;
            double left = at - 6 * p, top = ground - 5 - 9 * Math.Sin(Math.PI * p * .8);
            dc.PushOpacity(1 - p);
            dc.DrawLine(grass, new(left, top), new(left + 2, top - 2));
            dc.Pop();
        }
        dc.Pop();
        if (mown is > 0 and < 1) Gardener(dc, runner, ground, Math.Min(PhraseBed.Unit(mown / .08), PhraseBed.Unit((1 - mown) / .08)));

        var accent = Colour("Accent");
        double last = double.NegativeInfinity;
        for (var i = 0; i < doubts.Count; i++)
        {
            var place = PhraseBed.Place(doubts[i], row.Part.Text);
            if (bed.Picks.Any(pick => pick.Place == place)) continue;
            // Neighbours do not cover each other.
            var x = last = Math.Max(last + 11, Edge + length * place);
            var grown = PhraseBed.Ease(bed.Bloomed(i, now));
            Daisy(dc, accent, x, ground, grown, 0, doubts[i] == lit);
            if (grown > .5) daisies.Add((x, doubts[i]));
        }
        foreach (var (place, at) in bed.Picks)
            if (PhraseBed.Picked(at, now) is var gone and < 1) Daisy(dc, accent, Edge + length * place, ground, 1, gone, false);
        // Clicks between the rays of a daisy must reach it too.
        foreach (var (x, _) in daisies) dc.DrawRectangle(Brushes.Transparent, null, new(x - Reach, 0, 2 * Reach, ActualHeight));
    }

    private static void Daisy(DrawingContext dc, Brush brush, double x, double ground, double grown, double gone, bool big)
    {
        if (grown <= 0) return;
        double y = ground - 3 - 9 * grown - 9 * PhraseBed.Ease(gone), radius = (big ? 5.6 : 4.7) * grown;
        dc.PushOpacity(1 - gone);
        if (gone == 0) dc.DrawLine(Stroke(brush, 1), new(x, ground), new(x, y + radius * .6));
        var pen = Stroke(brush, 1.3);
        for (var i = 0; i < 12; i++)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * i / 12 + gone * 2);
            dc.DrawLine(pen, new(x + sin * radius * .42, y - cos * radius * .42), new(x + sin * radius, y - cos * radius));
        }
        dc.Pop();
    }

    /// <summary>The gardener of the scale, smaller and with a mower in place of the box (second-listener.html).</summary>
    private void Gardener(DrawingContext dc, double x, double ground, double seen)
    {
        var ink = Colour("Ink");
        var (pen, thin) = (Stroke(ink, 1.6), Stroke(ink, 1.2));
        const double step = 5;
        double cycle = x / (2 * step), bob = -.7 * Math.Abs(Math.Sin(cycle * Math.Tau));
        void Line(params Point[] points)
        {
            for (var i = 1; i < points.Length; i++) dc.DrawLine(pen, points[i - 1], points[i]);
        }
        dc.PushOpacity(seen);
        dc.PushTransform(new TranslateTransform(x, ground));
        // A planted foot moves backwards by precisely the distance travelled.
        foreach (var offset in (double[])[0, .5])
        {
            var p = ((cycle + offset) % 1 + 1) % 1;
            var foot = p < .5 ? step * (.5 - 2 * p) : step * (2 * p - 1.5);
            var lift = p >= .5 ? 2.8 * Math.Sin((p - .5) * Math.Tau) : 0;
            Line(new(0, -6 + bob), new(foot * .55 + .5, -3.5 - lift * .5), new(foot, -1 - lift), new(foot + 1.4, -1 - lift));
        }
        Line(new(0, -9.5 + bob), new(0, -6 + bob));
        Line(new(-1, -9 + bob), new(1.5, -7 + bob), new(5, -7));
        Line(new(1, -9 + bob), new(5, -7), new(10, -2.4));
        dc.PushTransform(new TranslateTransform(0, -12.4 + bob));
        dc.PushTransform(new RotateTransform(7));
        dc.DrawEllipse(null, pen, default, 2.6, 2.6);
        Line(new(-2.8, -1.5), new(-1.4, -2.8), new(1.4, -2.8), new(2.8, -1.5));
        Line(new(-2.8, -1.5), new(4.5, -1.5));
        dc.Pop();
        dc.Pop();
        for (var i = 0; i < 3; i++)
        {
            var (sin, cos) = Math.SinCos(x / 2.4 + i * Math.PI / 3);
            dc.DrawLine(thin, new(10 - 2.2 * cos, -2.4 - 2.2 * sin), new(10 + 2.2 * cos, -2.4 + 2.2 * sin));
        }
        dc.Pop();
        dc.Pop();
    }

    private Doubt? Under(Point at)
    {
        foreach (var (x, doubt) in daisies.OrderBy(item => Math.Abs(item.X - at.X)))
            return Math.Abs(x - at.X) <= Reach ? doubt : null;
        return null;
    }

    private void Light(Doubt? doubt)
    {
        if (lit == doubt) return;
        lit = doubt;
        Cursor = doubt == null ? null : Cursors.Hand;
        Lit?.Invoke(this, doubt);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e) => Light(Under(e.GetPosition(this)));
    protected override void OnMouseLeave(MouseEventArgs e) => Light(null);

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (Under(e.GetPosition(this)) is not { } doubt) return;
        e.Handled = true;
        Chosen?.Invoke(this, doubt);
    }
}
