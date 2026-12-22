using HandySteno.Motion;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    private Brush Ink = Brushes.Black, Muted = Brushes.Gray, Accent = Brushes.Black;
    private readonly Dictionary<int, Brush> speakerColors = new();
    private readonly Dictionary<string, Brush> palette = new();
    private Brush[] rainbow = [];
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Brush, Dictionary<double, Pen>> Pens = new();
    private static readonly Geometry TractorBody = FrozenShape("M-10,-10 Q-10,-19 0,-19 Q8,-19 10,-11 M-6,-19 V-27 Q-6,-29 -3,-29 H6 Q9,-29 9,-26 V-17 M-10,-29 Q1,-31 12,-29 M7,-26 V-20 M10,-17 H18 Q23,-17 23,-12 V-7 H10 M20,-14 V-10 M15,-17 V-23 Q15,-25 17,-25 H18");
    private static readonly Geometry MowerBody = FrozenShape("M23,-7 L29,-3 H35 M23,-3 H35 M23,-3 V0 M26,-3 V0 M29,-3 V0 M32,-3 V0 M35,-3 V0");
    private static readonly Geometry PlowBody = FrozenShape("M0,0 L-5,2 L-8,-1 M-5,2 L-8,18 M-5,13 Q-4,17 -8,18 L-4,14");
    private static readonly Geometry SureFace = FrozenShape("M-1,-12 Q1,-10 2,-12");
    private static readonly Geometry WeakFace = FrozenShape("M-1,-11 Q1,-13 2,-11");
    private static readonly Geometry ListeningFace = FrozenShape("M-1,-12 H2");
    private Brush ColorFor(int? speaker) => speaker is int id && speakerColors.TryGetValue(id, out var brush) ? brush : Muted;
    private void ReadTheme()
    {
        Ink = (Brush)FindResource("Ink");
        Muted = (Brush)FindResource("Muted");
        Accent = (Brush)FindResource("Accent");
        palette.Clear();
        speakerColors.Clear();
        palette["Ink"] = Ink;
        palette["Muted"] = Muted;
        rainbow = [.. Enumerable.Range(1, 6).Select(i => (Brush)FindResource($"Speaker{i}"))];
        foreach (int id in Speakers)
        {
            string key = SpeakerBrush.Key(id);
            if (!palette.TryGetValue(key, out var brush)) palette[key] = brush = (Brush)FindResource(key);
            speakerColors[id] = brush;
        }
    }
    private static double Unit(double x) => Math.Clamp(x, 0, 1);
    private static double Ease(double x) { x = Unit(x); return x * x * (3 - 2 * x); }
    private static double Mix(double a, double b, double p) => a + (b - a) * p;
    private static Pen Pen(Brush brush, double width = 1)
    {
        var cache = Pens.GetOrCreateValue(brush);
        if (!cache.TryGetValue(width, out var pen))
        {
            pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (pen.CanFreeze) pen.Freeze();
            cache[width] = pen;
        }
        return pen;
    }
    private static void Line(DrawingContext dc, Brush brush, double width, params Point[] points)
    {
        for (int i = 1; i < points.Length; i++) dc.DrawLine(Pen(brush, width), points[i - 1], points[i]);
    }
    private static Geometry FrozenShape(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
    private void Text(DrawingContext dc, string text, double x, double y, double size, Brush? brush = null)
    {
        var label = new FormattedText(text, CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush ?? Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(1, ActualWidth - x - 5) };
        dc.DrawText(label, new Point(x, y));
    }

    private Brush BarBrush(int bar, bool final, Dictionary<double, SignFrame> signs) =>
        final && ReadyVoice != null ? ColorFor(barVoices[bar])
        : barPieces[bar] is { } piece && signs.TryGetValue(piece.StartS, out var sign) && sign.Motion.State is not ("нет" or "итог.серый")
            ? ColorFor(sign.Piece.Speaker ?? (sign.Piece.Speakers is { Length: > 0 } ? sign.Piece.Speakers[0] : null))
            : Muted;

    /// <summary>The blades exactly as the ready scale draws them: the unroll of the ring lands on them.</summary>
    internal RayGrass? Grass(UIElement layer)
    {
        if (!IsVisible || ActualWidth <= 0) return null;
        EnsureLayout();
        ReadTheme();
        var signs = RibbonFrame.Signs.ToDictionary(s => s.Piece.StartS);
        int bars = barPieces.Length;
        var tips = new double[bars];
        var colors = new Color[bars];
        var tops = new double[bars];
        double knob = X(PlaybackTime);
        for (int i = 0; i < bars; i++)
        {
            tips[i] = model.Peak(Math.Min(GardenData.Count - 1, (int)((i + .5) / bars * GardenData.Count))) * 20;
            colors[i] = (BarBrush(i, true, signs) as SolidColorBrush)?.Color ?? System.Windows.Media.Colors.Gray;
            tops[i] = GrassPlan.Top(knob - (Left + Span * (i + .5) / bars));
        }
        return new(TranslatePoint(new Point(Left, Ground + 13), layer), Span, tips, colors, tops);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        long since = BreezeBench.Current == null ? 0 : Stopwatch.GetTimestamp();
        Paint(dc);
        BreezeBench.Current?.Painted(since);
    }

    private void Paint(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        hits.Clear();
        EnsureLayout();
        ReadTheme();
        if (FishActive && CurrentZoom is { } zoom) { tiled = false; ClearTiles(); DrawFish(dc, zoom); return; }
        var now = Now;
        bool motion = Animate;
        var tractor = TractorFrame;
        var hm = HomeFrame;
        bool returning = hm.State == "возвращается.полив";
        bool merging = hm.State == "превращается.слияние";
        bool pulling = hm.State == "работает.трос";
        bool returningHome = hm.State is "возвращается" or "разворачивается" or "итог";
        double wave = pulling ? hm.Progress : returningHome ? 1 : 0;
        double pull = pulling ? Ease(hm.Progress) : returningHome ? 1 : 0;
        bool final = ready || !motion && !failed;
        var ribbon = RibbonFrame;
        double sweep = ribbon.Progress;
        bool leaving = Home?.Invoke() != null && GardenHomeMotion.At(hm).Place == GardenHomePlace.Leaving;
        bool displaySpeakers = ribbon.State != "скрыт";
        var strip = new Strip(final, stopped, wave, sweep, displaySpeakers, final && scene.Trip,
            model.Duration > 0 ? Position / model.Duration : 0, ribbon.Signs.ToDictionary(s => s.Piece.StartS));
        int bars = barPieces.Length;
        // The ribbon becomes the ground where the grass has risen, so no line crosses the grass.
        for (int i = 0; i < bars; i++)
            if (strip.Rise((i + .5) / bars) < 1 || !Grown((i + .5) / bars, strip.Progress))
                dc.DrawLine(Pen(Muted, .6), new(Left + Span * i / bars, strip.RopeY((double)i / bars)), new(Left + Span * (i + 1) / bars, strip.RopeY((double)(i + 1) / bars)));
        tiled = Still;
        if (tiled) { PlaceTiles(strip); return; }
        ClearTiles();
        DrawGrass(dc, strip, 0, bars);

        // A sign that is being taken away has no place among the marks any more.
        foreach (var gone in ribbon.Signs.Where(s => s is { Gone: true, Previous: not null } && s.Motion.State is ("стоит.на_ленте" or "уходит")))
        {
            if (!displaySpeakers || marks.Any(m => m.Start == gone.Piece.StartS)) continue;
            var old = new GardenMark(0, 0, null, [gone.Previous!]).As(gone.Previous!);
            double left = gone.Motion.State == "уходит" ? 1 - Ease(gone.Motion.Progress) : 1;
            if (left > 0) DrawMark(dc, old, X(gone.Previous!.StartS), Mix(Ground, SignY(old.Level), left), left, root: strip.Root((X(gone.Previous!.StartS) - Left) / Span));
        }
        for (int i = 0; i < marks.Count; i++)
            if (DrawSign(dc, strip, marks[i], selectedSign == hits.Count) is { } bounds) hits.Add((marks[i], bounds));

        if (!motion && (!started || stopped && !ready)) WaitingDaisy(dc);
        if (motion)
        {
            if (failed && tractor.Progress < 1)
            {
                dc.PushOpacity(1 - Ease(tractor.Progress));
                var (ink, accent) = (Ink, Accent);
                Ink = Accent = Muted;
                Tractor(dc, X(Position), Ground, 0, 0, 1, false, false);
                (Ink, Accent) = (ink, accent);
                dc.Pop();
            }
            else if (tractor.State is "нет" or "в очереди" || stopped && !ready)
                WaitingDaisy(dc);
            else if (!ready && !leaving)
            {
                double x = X(Position);
                double theta = (x - Left) / 8.5;
                if (returning || merging)
                {
                    double tx = X(hm.PositionSeconds);
                    double fold = merging ? Ease(hm.Progress) : 0;
                    double gy = Mix(Ribbon, Ground, fold);
                    Tractor(dc, tx, gy, theta, -2.5, 1 - fold, true, true);
                    if (returning) Water(dc, tx - 12, gy, now);
                    if (merging) DrawHomeRing(dc, new(Mix(tx + 10, Left, fold), gy - 9), Accent);
                }
                else if (pulling)
                {
                    var center = new Point(Left, Mix(Ground - 9, Ground + 6, pull));
                    DrawHomeRing(dc, center, Accent);
                    var tail = new Vector(Math.Sin(RaySignShape.TailAngle), -Math.Cos(RaySignShape.TailAngle)) * (8 * 1.26);
                    Line(dc, Accent, 1, center + tail, new Point(Left, strip.RopeY(0)));
                }
                else if (tractor.State != "итог")
                {
                    double intro = tractor.TransitionId is "TR-3" or "TR-4" ? Ease(tractor.Progress) : 1;
                    double normalDepth = model.Depth((int)(strip.Progress * 999));
                    double depth = tractor.State is "в конце" or "ждёт.звонка"
                        ? Mix(normalDepth, -2.5, Ease(tractor.Progress))
                        : tractor.TransitionId == "TR-12" ? Mix(-2.5, normalDepth, Ease(tractor.Progress)) : normalDepth;
                    Tractor(dc, x, Ground, theta, depth, intro, false, false);
                    if (hm.State == "превращается.раздвоение")
                    {
                        double split = Ease(hm.Progress);
                        Daisy(dc, Mix(x, x - 12, split), Ground - 9, 8 * (1 - split), [Accent], 12);
                        Line(dc, Accent, 1, new(x - 6, Ground - 4), new(x - 6 - 9 * split, Ground - 5));
                    }
                }
            }
            var gd = GardenerFrame;
            if (gd.TransitionId is "GD-4" or "GD-14" or "GD-15" or "GD-16" or "GD-22" or "GD-23" && ready) DrawGardenerWay(dc, gd, now);
            else if (gd.TransitionId == "GD-18" && gd.Progress < 1 || gd.State.StartsWith("работает.") || gd.State is "ждёт" or "превращается" or "летит" or "возвращается")
            {
                string? mood = model.Pieces.LastOrDefault(p => p.StartS <= gardener)?.Sign;
                var pose = gd.State == "работает.думает" ? GardenerPose.Think : gd.State is "работает.сажает" or "работает.пересаживает" or "работает.меняет" ? GardenerPose.Dig : GardenerPose.Stand;
                double x = X(gardener);
                if (gd.State == "работает.меняет") x = Mix(x < ActualWidth / 2 ? -25 : ActualWidth + 25, x, Ease(Math.Min(gd.Progress * 4, (1 - gd.Progress) * 4)));
                Walker(dc, x, Ground, now, gd.State == "работает.идёт", mood, pose);
            }
            if (strip.Trip) DrawTrip(dc, strip, hm);
            DrawFlight(dc, strip, hm);
        }
        if (!Embedded && final && !failed && model.Received > 0)
            dc.DrawRoundedRectangle(Accent, null, new Rect(Left - 3, Ground - 3, 6, 32), 3, 3);
        string message = status.Length > 0 ? status : scene.Message ?? "";
        if (!Embedded && message.Length > 0) Text(dc, message, Left, 2, 11);
    }

    /// <summary>What one picture of the whole scale needs, taken from the scene once.</summary>
    private sealed record Strip(bool Final, bool Stopped, double Wave, double Sweep, bool Speakers, bool Trip,
        double Progress, Dictionary<double, SignFrame> Signs)
    {
        private static readonly double Total = MotionTimings.Seconds("sweep"), Cut = MotionTimings.Seconds("sign_cut");
        /// <summary>The drive ends earlier than the sweep: the last sign needs time to fall or to grow.</summary>
        private static readonly double Drive = Total - Cut;
        /// <summary>How far along the scale the tractor is.</summary>
        public double Driven => Unit(Sweep * Total / Drive);
        /// <summary>Seconds since the front of the drive passed this place, below 0 before that.</summary>
        public double Since(double fraction) => Sweep * Total - Unit(fraction) * Drive;
        /// <summary>What has happened to the sign there: 0 not yet, 1 cut or grown.</summary>
        public double Turned(double fraction) => Sweep >= 1 ? 1 : Unit(Since(fraction) / Cut);
        public double Rise(double fraction) => Stopped ? 0 : Final ? 1 : GardenData.WaveRise(Wave, fraction);
        /// <summary>Where the stems stand: on the ribbon, and on the ground with the grass when it has risen.</summary>
        public double Root(double fraction) => Mix(RopeY(fraction), Ground + 13, Rise(fraction));
        public double RopeY(double fraction) => Ground - 6 * Math.Pow(Math.Sin(Math.PI * Unit((Wave * 1.2 - fraction) * 5)), 2);
    }

    private static int PeakAt(double fraction) => Math.Clamp((int)(fraction * GardenData.Count), 0, GardenData.Count - 1);
    private bool Grown(double fraction, double progress) => fraction <= progress && PeakAt(fraction) < model.Received;

    /// <summary>The blades around a sign shudder when it is cut or watered: 0..1 while they do.</summary>
    private double ShakeAt(Strip s, int bar) => s.Sweep >= 1 || nearestChange[bar] is var origin && origin < 0 ? -1
        : (s.Since(origin) - Math.Abs(origin - (bar + .5) / barPieces.Length) * .25) / MotionTimings.Seconds("grass_shake");

    // The blades are in front of the tractor, the hand is in front of the gardener.
    private double SignTurned(Strip s, GardenMark mark) =>
        s.Turned((mark.X + (!s.Trip ? 0 : s.Speakers ? -PlantAhead : -MowerAhead)) / Span);

    private void DrawGrass(DrawingContext dc, Strip s, int from, int to)
    {
        int bars = barPieces.Length;
        double knob = X(PlaybackTime);
        for (int i = from; i < to; i++)
        {
            double fraction = (i + .5) / bars;
            int index = PeakAt(fraction);
            if (!Grown(fraction, s.Progress)) continue;
            double x = Left + Span * fraction;
            double height = model.Peak(index) * 20;
            var brush = BarBrush(i, s.Final, s.Signs);
            double rise = s.Rise(fraction);
            double baseY = s.Root(fraction);
            double shake = 0;
            if (ShakeAt(s, i) is var t and >= 0 and < 1) shake = Math.Sin(t * Math.Tau * 2.5) * (1 - t) * Math.PI / 30;
            if (rise < 1)
            {
                double crest = 0;
                Line(dc, brush, 1.5, new(x, s.RopeY(fraction)), new(x, s.RopeY(fraction) + model.Depth(index) * (1 - rise) + 2 * crest));
            }
            if (rise > 0)
            {
                double tip = Mix(0, height, rise);
                Grow(dc, brush, x, baseY, tip, Lean(i, tip, Math.Tan(shake) * tip), Wind(x), 1, rise < 1 ? 0 : knob - x);
            }
        }
    }

    private static double Lean(int blade, double tip, double shake = 0) =>
        tip < 5 ? 0 : Math.Clamp((blade % 2 == 0 ? .7 : -.7) + shake, -1, 1);

    /// <summary>One blade of the scale, the loupe and the fisheye alike. The played place mows it as it goes past.</summary>
    private static void Grow(DrawingContext dc, Brush brush, double x, double ground, double tip, double lean, double wind, double size, double past)
    {
        if (tip < .6) { dc.DrawEllipse(brush, null, new(x, ground), .65, .65); return; }
        double width = Math.Round(1.4 * size, 1), stubble = GrassPlan.Stubble * size, top = GrassPlan.Top(past);
        if (top >= 1 || tip <= stubble) { Blade(dc, brush, width, x, ground, tip, lean, wind); return; }
        Blade(dc, Pale(brush, top), width, x, ground, tip, lean, wind);
        double part = stubble / tip;
        Blade(dc, brush, width, x, ground, stubble, lean * part, wind * part);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Brush, Dictionary<double, Brush>> Tops = new();
    private static Brush Pale(Brush brush, double opacity)
    {
        var shades = Tops.GetOrCreateValue(brush);
        if (shades.TryGetValue(opacity, out var pale)) return pale;
        pale = brush.Clone();
        pale.Opacity = brush.Opacity * opacity;
        pale.Freeze();
        return shades[opacity] = pale;
    }

    /// <summary>Returns the place for clicks, when the sign is there to be clicked.</summary>
    private Rect? DrawSign(DrawingContext dc, Strip s, GardenMark mark, bool selected)
    {
        if (!s.Signs.TryGetValue(mark.Start, out var sign) || sign.Motion.State == "нет") return null;
        if (sign.Fresh && sign.Motion.State is ("стоит.на_ленте" or "уходит")) return null;
        double x = Left + mark.X;
        double f = mark.X / Span, root = s.Root(f);
        double turned = SignTurned(s, mark);
        double visibility = s.Speakers ? 1 - Math.Pow(1 - turned, 3) : 1 - Ease(turned);
        if (s.Trip && !s.Speakers)
        {
            // The mower cuts the sign as its blades reach it; the head flies into the cart behind.
            double flight = turned;
            if (flight >= 1) return null;
            if (flight > 0)
            {
                double top = SignY(mark.Level);
                double lift = Ease(flight);
                double cart = Left + Span * s.Driven - CartBehind;
                double fx = Mix(x, cart, lift), fy = Mix(top, Ground + 5, lift) - 10 * Math.Sin(Math.PI * flight);
                // The cut stem goes with the head and is gone before the cart.
                double stem = (root - top) * (1 - Unit(flight * 1.6));
                if (stem > 1) Line(dc, mark.Speaker is { } id ? ColorFor(id) : Muted, .8, new(fx, fy), new(fx - (cart - x) * .15 * lift, fy + stem));
                DrawMark(dc, mark, fx, fy, 1 - .45 * lift, stem: false);
                return null;
            }
            visibility = 1;
        }
        var frame = sign.Motion;
        if (frame.State == "растёт") visibility *= Ease(frame.Progress);
        if (frame.State == "уходит") visibility *= 1 - Ease(frame.Progress);
        if (visibility <= 0) return null;
        double growth = frame.State switch
        {
            "стоит.на_ленте" or "итог" or "итог.серый" or "уходит" => 1,
            "растёт.до_ленты" => Ease(frame.Progress),
            _ => frame.TransitionId == "ZN-6" ? 1 : 0
        };
        var displayed = sign.Previous is { } previous && frame.State != "растёт" ? mark.As(previous)
            : sign.Piece != mark.Pieces[0] ? mark.As(sign.Piece) : mark;
        double y = Mix(Ground, Mix(Ground - 10, SignY(displayed.Level), growth), visibility);
        if (frame.State == "итог.серый")
        {
            Line(dc, Muted, .8, new(x, root), new(x, y));
            dc.DrawEllipse(Muted, null, new(x, y), 3, 3);
        }
        else if (visibility > 0) DrawStanding(dc, displayed, x, root, y, 1, visibility, Wind(x));
        if (visibility > .5 && s.Speakers)
        {
            var bounds = new Rect(x - 10, y - 9, 20, 18);
            if (IsKeyboardFocused && selected) dc.DrawRoundedRectangle(null, Pen(Ink), bounds, 3, 3);
            return bounds;
        }
        return null;
    }

    private void WaitingDaisy(DrawingContext dc)
    {
        if (Home == null) Daisy(dc, Left, Ground - 9, 8, [Accent], 24);
    }

    private static void Daisy(DrawingContext dc, double x, double y, double radius, IReadOnlyList<Brush> colors, int count)
    {
        if (radius <= 0) return;
        for (int i = 0; i < count; i++)
        {
            double a = i * Math.Tau / count;
            double r = radius * (.86 + .14 * Math.Cos(a * 3));
            Line(dc, colors[i % colors.Count], Math.Round(Math.Max(.65, radius / 7), 1),
                new(x + Math.Cos(a) * radius * .57, y + Math.Sin(a) * radius * .57),
                new(x + Math.Cos(a) * r, y + Math.Sin(a) * r));
        }
    }

    /// <summary>From the button «Кто говорит» to the scale and back: a daisy flies, on the ground it is the gardener.</summary>
    private void DrawGardenerWay(DrawingContext dc, HeroFrame gd, double now)
    {
        var ground = new Point(X(gardener), Ground - 9);
        if (gd.State is "летит" or "улетает")
        {
            if (GardenerHome?.Invoke() is not Point house) return;
            if (gd.State == "летит") DrawHomeFlight(dc, house, ground, gd.Progress, 16);
            else DrawHomeFlight(dc, ground, house, gd.Progress, 24);
            return;
        }
        double man = Ease(gd.State == "превращается" ? gd.Progress : 1 - gd.Progress);
        if (man < 1)
        {
            dc.PushOpacity(1 - man);
            dc.PushTransform(new ScaleTransform(1 - .5 * man, 1 - .5 * man, ground.X, ground.Y));
            DrawHomeRing(dc, ground, Accent);
            dc.Pop();
            dc.Pop();
        }
        if (man <= 0) return;
        dc.PushOpacity(man);
        dc.PushTransform(new ScaleTransform(.5 + .5 * man, .5 + .5 * man, ground.X, Ground));
        Walker(dc, ground.X, Ground, now, true, WorkSigns.Sure);
        dc.Pop();
        dc.Pop();
    }

    private void DrawFlight(DrawingContext dc, Strip s, HeroFrame hm)
    {
        var state = GardenHomeMotion.At(hm);
        if ((gardenerTrip ? GardenerHome : Home)?.Invoke() is not Point house || !state.Away || state.Place is not (GardenHomePlace.Leaving or GardenHomePlace.Returning)) return;
        // On the grass the tractor stands lower than on the ribbon.
        Point start = new(Left, s.Trip ? Ground + 4 : Ground - 9);
        Point end = hm.TransitionId == "HM-17" ? new(Left + Span, Ground + 4)
            : hm.TransitionId == "HM-11" ? new(X(Position), Ground - 8.5) : new(Left, Ground + 6);
        if (state.Place == GardenHomePlace.Leaving) DrawHomeFlight(dc, house, start, state.Flight, 16);
        else DrawHomeFlight(dc, end, house, state.Flight, s.Final ? 80 : 24);
    }

    private const double MowerAhead = 29, CartBehind = 23, RunnerSize = 1.4, PlantAhead = 7 * RunnerSize;

    /// <summary>The check box: the tractor with blades and a cart takes the signs away, the gardener runs and sticks them back.</summary>
    private void DrawTrip(DrawingContext dc, Strip s, HeroFrame hm)
    {
        double seen = hm.State switch
        {
            "превращается.раздвоение" => Ease(hm.Progress),
            "работает" => 1,
            "возвращается" => 1 - Ease(hm.Progress * 2.5),
            _ => 0
        };
        if (seen <= 0) return;
        // Before the drive the signs are still as they were.
        bool building = hm.State == "превращается.раздвоение", plants = building ? !s.Speakers : s.Speakers;
        double x = building ? Left : Left + Span * s.Driven, ground = Ground + 13;
        dc.PushOpacity(seen);
        if (plants)
        {
            // No time to think: every sign he runs past gets one jab.
            double hand = x - Left + PlantAhead;
            double jab = building ? 0 : marks.Select(m => 1 - Math.Abs(m.X - hand) / 9).Append(0).Max();
            dc.PushTransform(new ScaleTransform(RunnerSize, RunnerSize, x, ground));
            Walker(dc, x, ground, Now, !building && s.Driven < 1, WorkSigns.Sure, GardenerPose.Run, jab);
            dc.Pop();
        }
        else
        {
            Cart(dc, x, ground, building ? [] : marks.Where(m => s.Turned((m.X - MowerAhead) / Span) >= 1).Select(m => m.Speaker is { } id ? ColorFor(id) : Muted).TakeLast(12).ToArray());
            Tractor(dc, x, ground, (x - Left) / 8.5, -2.5, 1, false, false, mower: true);
        }
        dc.Pop();
    }

    private void Cart(DrawingContext dc, double x, double ground, IReadOnlyList<Brush> heads)
    {
        // A small cart hitched behind the mowing tractor; cut heads pile up in it.
        Line(dc, Accent, 1, new(x - 10, ground - 4), new(x - 15, ground - 4));
        Line(dc, Accent, 1.3, new(x - 31, ground - 9), new(x - 31, ground - 3), new(x - 15, ground - 3), new(x - 15, ground - 9));
        dc.DrawEllipse(null, Pen(Accent, 1), new(x - 23, ground - 1.2), 1.8, 1.8);
        for (int i = 0; i < heads.Count; i++)
        {
            int row = i / 4 % 3, column = i % 4;
            Daisy(dc, x - 28 + column * 3.6 + row * 1.8, ground - 7 - row * 2.4, 2.2, [heads[i]], 8);
        }
    }

    private void DrawMark(DrawingContext dc, GardenMark mark, double x, double y, double visibility, bool stem = true, double root = Ground)
    {
        if (mark.Speaker is not { } speaker)
        {
            if (stem) Line(dc, Muted, .8, new(x, root), new(x, y + 7.5 * visibility));
            Question(dc, x, y, visibility);
            return;
        }
        var color = ColorFor(speaker);
        if (stem) Line(dc, color, .8, new(x, root), new(x, y));
        Daisy(dc, x, y, 6 * visibility, [color], 12);
        // The seventh speaker and later share the colors of the first six.
        if (Math.Abs(speaker) <= 6) return;
        int count = 1 + (Math.Abs(speaker) - 7) / 6 % 5;
        for (int i = 0; i < count; i++)
        {
            double angle = i * Math.Tau / count;
            dc.DrawEllipse(Ink, null, new(x + Math.Cos(angle) * (count == 1 ? 0 : 1.7), y + Math.Sin(angle) * (count == 1 ? 0 : 1.7)), .65, .65);
        }
    }

    private static void Blade(DrawingContext dc, Brush brush, double width, double x, double ground, double tip, double bend, double wind)
    {
        // At rest the lean is under a pixel or so: a straight line looks the same and costs far less than a curve.
        if (wind == 0) { Line(dc, brush, width, new(x, ground), new(x + bend, ground - tip)); return; }
        bend += wind * tip * .8;
        Curve(dc, brush, width, new(x, ground), new(x + bend, ground - tip * (1 - .25 * wind * wind)));
    }

    // Grows straight up and bends towards the top.
    private static void Curve(DrawingContext dc, Brush brush, double width, Point root, Point top)
    {
        var shape = new StreamGeometry();
        using (var ctx = shape.Open())
        {
            ctx.BeginFigure(root, false, false);
            ctx.QuadraticBezierTo(new(root.X + (top.X - root.X) * .25, root.Y + (top.Y - root.Y) * .55), top, true, false);
        }
        shape.Freeze();
        dc.DrawGeometry(null, Pen(brush, width), shape);
    }

    /// <summary>A sign on its stem in the wind. Clicks still go to the place where it rests.</summary>
    private void DrawStanding(DrawingContext dc, GardenMark mark, double x, double ground, double y, double size, double visibility, double wind)
    {
        double head = x + wind * (ground - y) * .3;
        Curve(dc, mark.Speaker is { } id ? ColorFor(id) : Muted, .8, new(x, ground), new(head, mark.Speaker == null ? y + 7.5 * size * visibility : y));
        dc.PushTransform(new RotateTransform(wind * 20, head, y));
        dc.PushTransform(new ScaleTransform(size, size, head, y));
        DrawMark(dc, mark, head, y, visibility, stem: false);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>A question mark of short rays in all the colors: it may be anybody.</summary>
    private void Question(DrawingContext dc, double x, double y, double size)
    {
        if (size <= 0) return;
        const int arc = 6;
        Point On(double part)
        {
            double angle = Math.PI * (1 + 1.45 * part);
            return new(x + 3.3 * size * Math.Cos(angle), y + size * (-2.6 + 3.3 * Math.Sin(angle)));
        }
        double width = Math.Round(Math.Max(.6, 1.7 * size), 1);
        for (int i = 0; i < arc; i++) Line(dc, rainbow[i], width, On((i + .08) / arc), On((i + .92) / arc));
        Line(dc, rainbow[0], width, new(x, y + 1.1 * size), new(x, y + 2.6 * size));
        dc.DrawEllipse(rainbow[2], null, new(x, y + 5.6 * size), size, size);
    }

    private void Tractor(DrawingContext dc, double x, double ground, double angle, double depth, double reveal, bool reverse, bool passenger, bool mower = false)
    {
        dc.PushTransform(new TranslateTransform(x, ground));
        if (reverse) dc.PushTransform(new ScaleTransform(-1, 1));
        dc.PushOpacity(reveal);
        dc.DrawGeometry(null, Pen(Accent, 1.6), TractorBody);
        dc.DrawEllipse(null, Pen(Accent, 1.3), new(19, -5), 4.5, 4.5);
        for (int i = 0; i < 4; i++)
        {
            double a = angle + i * Math.Tau / 4;
            Line(dc, Accent, .9, new(19, -5), new(19 + 3.5 * Math.Cos(a), -5 + 3.5 * Math.Sin(a)));
        }
        double d = Math.Clamp(depth, -2.5, 12);
        double phi = Math.PI - Math.Asin(Math.Clamp((10 + d) / Math.Sqrt(388), -1, 1)) - Math.Atan2(18, -8);
        if (mower)
            dc.DrawGeometry(null, Pen(Accent, 1.4), MowerBody);
        else
        {
            dc.PushTransform(new TranslateTransform(-7, -10));
            dc.PushTransform(new RotateTransform(phi * 180 / Math.PI));
            dc.DrawGeometry(null, Pen(Accent, 1.5), PlowBody);
            dc.Pop(); dc.Pop();
        }
        int pose = TractorFrame.State switch { "работает.смотрит" => 1, "работает.курит" => 2, _ => 0 };
        var driver = TractorFrame;
        bool shrug = driver.TransitionId == "TR-14";
        double hx = pose == 1 ? Mix(1, -12, Ease(driver.Progress))
            : driver.TransitionId == "TR-8" ? Mix(-12, 1, Ease(driver.Progress)) : shrug ? Mix(1, -12, Ease(driver.Progress)) : 1;
        dc.DrawEllipse(null, Pen(Ink, 1.1), new(hx, -24), 2.6, 2.6);
        Line(dc, Ink, 1.1, new(hx - 3, -25), new(hx + 4, -25));
        Line(dc, Ink, 1.1, new(hx - 3, -17), new(hx, -21), new(hx + 4, -17));
        if (shrug) Line(dc, Ink, 1, new(hx - 9, -23), new(hx - 6, -19), new(hx, -21), new(hx + 6, -19), new(hx + 9, -23));
        if ((pose == 2 || driver.TransitionId == "TR-10" && driver.Progress < 1) && !shrug)
        {
            double extinguish = driver.TransitionId == "TR-10" ? Ease(driver.Progress) : 0;
            Line(dc, Muted, .8, new(hx + 1, -22), new(hx + 5, -23 + 9 * extinguish));
            dc.PushOpacity(pose == 2 ? Ease(driver.Progress) : 1 - extinguish);
            dc.DrawEllipse(Accent, null, new(hx + 5, -23 + 9 * extinguish), .7, .7);
            for (int i = 0; i < 3; i++)
            {
                double p = (Now / MotionTimings.Seconds("smoke_min") * 2 + i / 3d) % 1;
                dc.PushOpacity(Math.Sin(p * Math.PI) * .55);
                dc.DrawEllipse(null, Pen(Muted, .5), new(hx + 6 + p * 3, -27 - p * 12), 1 + p * 2, .6 + p);
                dc.Pop();
            }
        }
        if ((pose == 2 || driver.TransitionId == "TR-10" && driver.Progress < 1) && !shrug) dc.Pop();
        if (passenger)
        {
            dc.DrawEllipse(null, Pen(Ink), new(-4, -24), 2.6, 2.6);
            dc.DrawRectangle(null, Pen(Accent, 1.1), new Rect(-27, -7, 14, 5));
            Line(dc, Accent, 1, new(-13, -5), new(-8, -8));
            dc.DrawEllipse(null, Pen(Accent), new(-24, -2), 1.7, 1.7);
            dc.DrawEllipse(null, Pen(Accent), new(-16, -2), 1.7, 1.7);
            DrawBoxFlowers(dc, -24, -8);
        }
        dc.Pop();
        for (int i = 0; i < 24; i++)
        {
            double a = angle + i * Math.Tau / 24;
            double b = angle + (i < 12 ? i * Math.Tau / 12 : i < 20 ? (i - 12) * Math.Tau / 8 : (i - 20) * Math.Tau / 4);
            double r1 = Mix(4.5, i < 12 ? 7.6 : i < 20 ? 2.1 : .3, reveal);
            double r2 = Mix(7.7, i < 12 ? 8.5 : i < 20 ? 6.65 : 2.1, reveal);
            double t = Mix(a, b, reveal);
            Point a1 = new(Math.Sin(t) * r1, -8.5 - Math.Cos(t) * r1);
            Point a2 = new(Math.Sin(t) * r2, -8.5 - Math.Cos(t) * r2);
            if (i < 12)
            {
                a1 = new(Mix(a1.X, Math.Sin(b) * 7.6 - Math.Cos(b) * 1.55, reveal), Mix(a1.Y, -8.5 - Math.Cos(b) * 7.6 - Math.Sin(b) * 1.55, reveal));
                a2 = new(Mix(a2.X, Math.Sin(b) * 7.6 + Math.Cos(b) * 1.55, reveal), Mix(a2.Y, -8.5 - Math.Cos(b) * 7.6 + Math.Sin(b) * 1.55, reveal));
            }
            Line(dc, Accent, 1.15, a1, a2);
        }
        if (reverse) dc.Pop();
        dc.Pop();
    }

    private enum GardenerPose { Stand, Think, Dig, Run }

    private void Walker(DrawingContext dc, double x, double ground, double now, bool moving, string? emotion, GardenerPose pose = GardenerPose.Stand, double jab = 0)
    {
        double step = moving ? Math.Sin(now * (pose == GardenerPose.Run ? 30 : 18)) * (pose == GardenerPose.Run ? 4.5 : 3) : 0;
        dc.PushTransform(new TranslateTransform(x, ground));
        // Thinking: the head goes down a little, a hand to the chin, three dots run.
        double nod = pose == GardenerPose.Think ? 1.2 : pose == GardenerPose.Dig ? 2 : 0;
        dc.DrawEllipse(null, Pen(Ink, 1.2), new(nod * .5, (moving ? -13 : -12) + nod), 3.5, 3.8);
        dc.DrawEllipse(Ink, null, new(1.2 + nod * .5, -14 + nod), .55, .55);
        dc.PushTransform(new TranslateTransform(nod * .5, nod));
        dc.DrawGeometry(null, Pen(Ink, .8), emotion is WorkSigns.Weak or WorkSigns.Unknown ? WeakFace : emotion != null ? SureFace : ListeningFace);
        dc.Pop();
        Line(dc, Accent, 1.4, new(0, -9), new(0, -4), new(-2 - step, 0));
        Line(dc, Accent, 1.4, new(0, -4), new(2 + step, 0));
        if (pose == GardenerPose.Think)
        {
            Line(dc, Accent, 1.2, new(-8, -5), new(-3, -8), new(0, -8), new(3, -7), new(2.5, -9.5));
            for (int i = 0; i < 3; i++)
                dc.DrawEllipse(Ink, null, new(6 + i * 2.6, -22 - (Math.Floor(now * 4) % 3 == i ? 1.2 : 0)), .7, .7);
        }
        else if (pose == GardenerPose.Dig)
        {
            // The tail-spade goes into the ground and back.
            double dig = Math.Abs(Math.Sin(now * 9)) * 3;
            Line(dc, Accent, 1.2, new(-8, -5), new(-3, -8), new(0, -8), new(5, -5 + dig));
            Line(dc, Accent, 1.4, new(5, -5 + dig), new(7, 1 + dig * .4));
        }
        else if (pose == GardenerPose.Run)
        {
            Line(dc, Accent, 1.2, new(-8, -5), new(-3, -8), new(0, -8), new(5, -8 + 4 * jab));
            Line(dc, Accent, 1.4, new(5, -8 + 4 * jab), new(7, -5 + 5 * jab));
        }
        else Line(dc, Accent, 1.2, new(-8, -5), new(-3, -8), new(0, -8), new(3, -7), new(4, moving ? -5 : -11));
        dc.DrawRectangle(null, Pen(Accent), new Rect(-23, -6, 13, 5));
        dc.DrawEllipse(null, Pen(Accent), new(-20, -1), 1.5, 1.5);
        dc.DrawEllipse(null, Pen(Accent), new(-12, -1), 1.5, 1.5);
        Line(dc, Accent, 1, new(-10, -5), new(-8, -5));
        DrawBoxFlowers(dc, -21, -7);
        if (pose != GardenerPose.Stand) { }
        else if (!moving && !busy) Text(dc, "…", 4, -25, 10);
        else if (emotion is WorkSigns.Weak or WorkSigns.Unknown) Text(dc, "?", 4, -25, 10);
        dc.Pop();
    }

    private void DrawBoxFlowers(DrawingContext dc, double x, double y)
    {
        int count = Math.Min(5, Speakers.Length);
        for (int i = 0; i < count; i++)
            Daisy(dc, x + i * 10.0 / Math.Max(1, count - 1), y, 1.6, [ColorFor(Speakers[(i + (Speakers.Length > 5 ? (int)(Now * 2) : 0)) % Speakers.Length])], 8);
    }

    private void Water(DrawingContext dc, double x, double ground, double now)
    {
        for (int i = 0; i < 6; i++)
        {
            double p = (now * 3 + i / 6.0) % 1;
            dc.DrawEllipse(Accent, null, new(x - p * 9, ground - 8 + p * p * 27), .7, 1);
        }
    }
}
