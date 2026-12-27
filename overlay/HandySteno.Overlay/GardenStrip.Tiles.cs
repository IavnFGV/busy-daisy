using HandySteno.Motion;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// On the ready scale only the wind moves, near the hand, and the tractor of the check box with what is around it. So the grass lies in short tiles and
/// every sign is a picture of its own: a frame of the breeze draws again what bends, WPF renders again that piece of the window.
/// </summary>
public sealed partial class GardenStrip
{
    private const int TileBars = 20;
    private const double BreezeEdge = BreezeRadius * Breeze.Edge;

    private sealed class Tile : DrawingVisual
    {
        public double From, To;
        public bool Bent;
        /// <summary>How far the tractor has changed what is drawn here: another number, another picture.</summary>
        public Func<double>? Stage;
        public double Painted;
        public required Action<DrawingContext> Draw;
        public void Paint() { using var dc = RenderOpen(); Draw(dc); }
        // Clicks belong to the strip: it knows where the signs rest.
        protected override HitTestResult? HitTestCore(PointHitTestParameters hit) => null;
    }

    private readonly List<Tile> tiles = [];
    private bool tiled;
    private Strip? tileStrip;

    private bool Still => Embedded && ready && !FishActive && (scene.Trip || !SceneMoving) && TractorFrame.State == "итог" && GardenerFrame.State is "итог" or "дома";

    protected override int VisualChildrenCount => tiles.Count;
    protected override Visual GetVisualChild(int index) => tiles[index];

    private void PlaceTiles(Strip strip)
    {
        ClearTiles();
        tileStrip = strip;
        int bars = barPieces.Length;
        for (int first = 0; first < bars; first += TileBars)
        {
            int from = first, to = Math.Min(bars, first + TileBars);
            Add(new Tile { From = Left + Span * from / bars, To = Left + Span * to / bars, Draw = dc => DrawGrass(dc, tileStrip, from, to),
                Stage = () => Enumerable.Range(from, to - from).Sum(i => Unit(ShakeAt(tileStrip, i))) });
        }
        foreach (var mark in marks)
        {
            bool selected = !strip.Trip && selectedSign == hits.Count;
            Rect? bounds = null;
            Add(new Tile { From = Left + mark.X, To = Left + mark.X, Draw = dc => bounds = DrawSign(dc, tileStrip, mark, selected),
                Stage = () => SignTurned(tileStrip, mark) });
            // A sign that is being cut or grown is not there to be clicked.
            if (!strip.Trip && bounds is { } place) hits.Add((mark, place));
        }
        if (strip.Trip) Add(new Tile { From = Left, To = Left, Stage = () => Now, Draw = dc =>
        {
            DrawTrip(dc, tileStrip, HomeFrame);
            DrawFlight(dc, tileStrip, HomeFrame);
        } });
    }

    private void Add(Tile tile)
    {
        tiles.Add(tile);
        AddVisualChild(tile);
        tile.Bent = Reached(tile);
        tile.Painted = tile.Stage?.Invoke() ?? 0;
        tile.Paint();
    }

    private void ClearTiles()
    {
        foreach (var tile in tiles) RemoveVisualChild(tile);
        tiles.Clear();
    }

    private double HandX => pointerOnLoupe ? X(cursorTime) : pointerX;
    private bool Reached(Tile tile)
    {
        return breeze.Blowing(Now) && Near(HandX) || played.Blowing(Now) && Near(X(PlaybackTime));
        bool Near(double x) => tile.From - BreezeEdge < x && x < tile.To + BreezeEdge;
    }

    private double mownTo = Left;

    /// <summary>Without wind (a pause, no animation) nothing else draws the grass that the played place went over.</summary>
    private void MowTo(double x)
    {
        if (Math.Abs(x - mownTo) < .5) return;
        double from = Math.Min(x, mownTo) - GrassPlan.Edge, to = Math.Max(x, mownTo);
        mownTo = x;
        if (!tiled || layoutDirty || cachedSpan != Span) { InvalidateVisual(); return; }
        foreach (var tile in tiles)
            if (tile.To >= from && tile.From <= to) tile.Paint();
    }

    /// <summary>One frame of the breeze.</summary>
    private void Sway()
    {
        long since = BreezeBench.Current == null ? 0 : Stopwatch.GetTimestamp();
        bool trip = tileStrip is { Trip: true };
        if (trip)
        {
            var sweep = scene.Ribbon;
            tileStrip = tileStrip! with { Sweep = sweep.Progress, Speakers = sweep.State != "скрыт" };
        }
        foreach (var tile in tiles)
        {
            bool bent = Reached(tile);
            double stage = trip ? tile.Stage?.Invoke() ?? 0 : tile.Painted;
            if (bent || tile.Bent || stage != tile.Painted) tile.Paint();
            tile.Painted = stage;
            tile.Bent = bent;
        }
        BreezeBench.Current?.Painted(since);
    }
}
