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

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        hits.Clear();
        EnsureLayout();
        ReadTheme();
        if (FishActive && CurrentZoom is { } zoom) { DrawFish(dc, zoom); return; }
        var now = Now;
        bool motion = Animate;
        double age = finishAt >= 0 ? now - finishAt : -1;
        double returnProgress = Ease((age - .61) / 2.1);
        double wave = Unit((age - 3.48) / .52);
        double pull = Ease((age - 3.35) / .18);
        bool final = ready || !motion && !failed;
        double sweepAge = SweepAge(now);
        double sweep = motion && final ? Unit(sweepAge / 1.6) : 1;
        var home = Home?.Invoke();
        var homeState = HomeAt(now);
        bool inFlight = home != null && homeState.Place is GardenHomePlace.Leaving or GardenHomePlace.Returning;
        bool leaving = inFlight && homeState.Place == GardenHomePlace.Leaving;
        bool displaySpeakers = home != null && final && Sweeping(now) ? sweepSpeakers : showSpeakers;
        bool mowing = !leaving && sweep < 1 && !displaySpeakers;
        double mowFrom = Left - 10, mowTo = ActualWidth + 45;
        double mowX = Mix(mowFrom, mowTo, sweep);
        var cart = new List<Brush>();
        double progress = model.Duration > 0 ? model.Position / model.Duration : 0;
        double ribbonProgress = final ? 1 : returnProgress;
        double RopeY(double fraction) => Ground - 6 * Math.Pow(Math.Sin(Math.PI * Unit((wave * 1.2 - fraction) * 5)), 2);
        int bars = barPieces.Length;
        for (int i = 0; i < bars; i++)
            dc.DrawLine(Pen(Muted, .6), new(Left + Span * i / bars, RopeY((double)i / bars)), new(Left + Span * (i + 1) / bars, RopeY((double)(i + 1) / bars)));
        for (int i = 0; i < bars; i++)
        {
            double fraction = (i + .5) / bars;
            int index = Math.Min(GardenModel.Count - 1, (int)(fraction * GardenModel.Count));
            if (fraction > progress || index >= model.Received) continue;
            double x = Left + Span * fraction;
            double height = model.Peak(index) * 20;
            var piece = barPieces[i];
            Brush brush = final && ReadyVoice != null ? ColorFor(barVoices[i])
                : piece != null && piece.StartS <= gardener
                    ? ColorFor(piece.Speaker ?? (piece.Speakers is { Length: > 0 } ? piece.Speakers[0] : null))
                    : Muted;
            double rise = stopped ? 0 : final ? 1 : GardenModel.WaveRise(wave, fraction);
            double baseY = Mix(RopeY(fraction), Ground + 13, rise);
            double shake = 0;
            if (sweep < 1 && nearestChange[i] >= 0)
            {
                double origin = nearestChange[i];
                double t = (sweepAge - origin * .8 - Math.Abs(origin - fraction) * .25) / .45;
                if (t >= 0 && t < 1) shake = Math.Sin(t * Math.Tau * 2.5) * (1 - t) * Math.PI / 30;
            }
            if (rise < 1)
            {
                double crest = motion && now - revisedAt < .65 ? Math.Max(0, 1 - Math.Abs((now - revisedAt) / .65 - fraction) * 5) : 0;
                Line(dc, brush, 1.5, new(x, RopeY(fraction)), new(x, RopeY(fraction) + model.Depth(index) * (1 - rise) + 2 * crest));
            }
            if (rise > 0)
            {
                double tip = Mix(0, height, rise);
                if (tip < .6) dc.DrawEllipse(brush, null, new(x, baseY), .65, .65);
                else
                {
                    double bend = tip < 5 ? 0 : Math.Clamp((i % 2 == 0 ? .7 : -.7) + Math.Tan(shake) * tip, -1, 1);
                    var blade = new StreamGeometry();
                    using (var ctx = blade.Open())
                    {
                        ctx.BeginFigure(new(x, baseY), false, false);
                        ctx.QuadraticBezierTo(new(x + bend * .25, baseY - tip * .55), new(x + bend, baseY - tip), true, false);
                    }
                    dc.DrawGeometry(null, Pen(brush, 1.4), blade);
                }
            }
        }

        foreach (var mark in marks)
        {
            if ((!final || failed || sowing) && mark.Pieces[0].StartS > gardener) continue;
            double x = Left + mark.X;
            double f = mark.X / Span;
            double visibility = displaySpeakers || leaving && final ? 1 : 0;
            if (sweep < 1 && displaySpeakers) visibility = Ease((sweep - f * .7) / .3);
            if (mowing)
            {
                // The mower cuts the sign as its blades reach it; the head flies into the cart behind.
                double flight = (sweep - (x - 29 - mowFrom) / (mowTo - mowFrom)) * 1.6 / .4;
                if (flight >= 1) { cart.Add(mark.Speakers.Count > 0 ? ColorFor(mark.Speakers[0]) : Muted); continue; }
                if (flight > 0)
                {
                    double top = Ribbon - mark.Level * 16;
                    double lift = Ease(flight);
                    double fx = Mix(x, mowX - 23, lift), fy = Mix(top, Ribbon - 9, lift) - 14 * Math.Sin(Math.PI * flight);
                    Line(dc, Muted, .8, new(x, Ground), new(x, Mix(top, Ground - 3, Ease(flight * 3))));
                    DrawMark(dc, mark, fx, fy, 1 - .45 * lift, now, stem: false);
                    continue;
                }
                visibility = 1;
            }
            if ((!final && !busy && age < 0 || sowing) && planted.TryGetValue(mark.Pieces[0].StartS, out double plantedAt))
                visibility *= Ease((now - plantedAt) / .15);
            if (visibility <= 0) continue;
            double growth = final && !failed ? 1 : Ease((ribbonProgress - (1 - f)) * 8);
            double y = Mix(Ground - 10, Ribbon - mark.Level * 16, growth);
            y = Mix(Ground, y, visibility);
            var displayed = mark;
            bool replant = false;
            foreach (var piece in mark.Pieces) replant |= changedSet.Contains(piece);
            if (motion && replant && ReplantOf(mark) is { } step && now < step.PlantEnd)
            {
                // Old sign until it is dug out, then the new one grows.
                if (now < step.DigEnd) displayed = step.Old ?? mark;
                if (now >= step.ThinkEnd)
                    visibility *= now < step.DigEnd ? 1 - Ease((now - step.ThinkEnd) / .3) : Ease((now - step.DigEnd) / .4);
                y = Mix(Ground, y, visibility);
            }
            if (motion && editing != null && SamePlace(editing, mark) && now - editAt < 1.2)
            {
                double elapsed = now - editAt;
                if (elapsed < .6)
                {
                    displayed = editing;
                    visibility *= 1 - Ease((elapsed - .35) / .25);
                    y += 3 * Math.Sin(Math.PI * Unit((elapsed - .35) / .25));
                }
                else visibility *= Ease((elapsed - .6) / .3);
            }
            if (visibility > 0) DrawMark(dc, displayed, x, y, visibility, now);
            if (visibility > .5 && displaySpeakers)
            {
                var bounds = new Rect(x - 10, y - 9, 20, 18);
                if (IsKeyboardFocused && selectedSign == hits.Count) dc.DrawRoundedRectangle(null, Pen(Ink), bounds, 3, 3);
                hits.Add((mark, bounds));
            }
        }

        if (!motion && (!started || stopped && !ready)) WaitingDaisy(dc);
        if (motion)
        {
            if (failed && !ready)
            {
                dc.PushOpacity(1 - Ease((now - failedAt) / .45));
                var (ink, accent) = (Ink, Accent);
                Ink = Accent = Muted;
                Tractor(dc, X(model.Position), Ground, 0, 0, 1, false, false);
                (Ink, Accent) = (ink, accent);
                dc.Pop();
            }
            else if ((stopped && !ready) || !started)
                WaitingDaisy(dc);
            else if (!ready && !leaving)
            {
                double intro = resume ? 1 : Ease((now - opened - HomeDeparture - .12) / .9);
                double x = X(model.Position);
                if (intro < 1) x += 32 * Math.Sin(Math.PI * intro);
                double theta = (x - Left) / 8.5;
                double depth = busy || noSpeech ? -2.5 : model.Depth((int)(progress * 999));
                if (age >= 0 && noSpeech && !(home != null && age >= 1.2))
                    Tractor(dc, x, Ground, theta, -2.5, home != null ? 1 - Ease((age - .8) / .4) : 1, false, false);
                else if (age >= 0 && !noSpeech)
                {
                    if (age < 3.35)
                    {
                        double tx = Mix(Left + Span, Left, returnProgress);
                        double gy = Mix(Ground, Ribbon, Ease(age / .43)) + 21 * Ease((age - 2.71) / .45);
                        double fold = Ease((age - 2.95) / .4);
                        Tractor(dc, tx, gy, theta, -2.5, 1 - fold, true, age >= .25);
                        if (age < .25) Walker(dc, Mix(X(gardener), tx + 8, Ease(age / .25)), Ground, now, true, WorkSigns.Sure);
                        if (age >= .61 && age < 2.71) Water(dc, tx - 12, gy, now);
                        if (fold > 0)
                        {
                            var center = new Point(Mix(tx + 10, Left, fold), home != null ? Mix(gy - 9, Ground - 9, fold) : gy - 9);
                            if (home != null) DrawHomeRing(dc, center, Accent);
                            else Daisy(dc, center.X, center.Y, 8, [Accent], 24);
                        }
                    }
                    else
                    {
                        if (home == null)
                        {
                            Daisy(dc, Left, Mix(Ground - 9, Ground + 6, pull), 7 * (1 - pull), [Accent], 24);
                            dc.DrawRoundedRectangle(Accent, null, new Rect(Left - 3 * pull, RopeY(0) - 3, 6 * pull, 32 * pull), 3 * pull, 3 * pull);
                        }
                        else if (age < 3.53)
                        {
                            var center = new Point(Left, Mix(Ground - 9, Ground + 6, pull));
                            DrawHomeRing(dc, center, Accent);
                            var tail = new Vector(Math.Sin(RaySignShape.TailAngle), -Math.Cos(RaySignShape.TailAngle)) * (8 * 1.26);
                            Line(dc, Accent, 1, center + tail, new Point(Left, RopeY(0)));
                        }
                    }
                }
                else if (age < 0)
                {
                    Tractor(dc, x, Ground, theta, depth, intro, false, false);
                    if (intro > .05 && intro < .65)
                    {
                        double split = Ease(intro / .65);
                        Daisy(dc, Mix(x, x - 12, split), Ground - 9, 8 * (1 - split), [Accent], 12);
                        Line(dc, Accent, 1, new(x - 6, Ground - 4), new(x - 6 - 9 * split, Ground - 5));
                    }
                    if (intro > .2)
                    {
                        string? emotion = null;
                        foreach (var piece in model.Pieces)
                            if (piece.StartS <= gardener) emotion = piece.Sign; else break;
                        double gx = X(gardener);
                        if (busy)
                        {
                            double last = 0;
                            foreach (var piece in model.Pieces)
                                if (piece.StartS <= gardener) last = piece.StartS; else break;
                            gx = X(last);
                        }
                        if (intro < .85)
                        {
                            dc.PushOpacity(Ease((intro - .2) / .65));
                            Walker(dc, Mix(x, gx, intro), Ground, now, false, emotion);
                            dc.Pop();
                        }
                        else if (now >= replantEnd) Walker(dc, gx, Ground, now, !busy && now - speakerAt < .8, emotion);
                    }
                    else Daisy(dc, x - 8 * intro, Ground - 9, 8, [Accent], 24);
                }
            }
            if (final && !failed && !leaving && (sweep < 1 || home != null && sweepAge >= 1.6 && sweepAge < 1.9))
            {
                double tx = home != null || mowing ? mowX : Left + Span * sweep;
                double reveal = home != null ? Ease(sweepAge / .18) * (1 - Ease((sweepAge - 1.6) / .3)) : 1;
                Tractor(dc, tx, Ribbon, tx / 8.5, -2.5, reveal, false, displaySpeakers, !displaySpeakers);
                dc.PushOpacity(reveal);
                if (displaySpeakers) Water(dc, tx - 12, Ribbon, now);
                else Cart(dc, tx, Ribbon, cart);
                dc.Pop();
            }
            bool sowFlight = final && (sowing || now - sowReturnAt < HomeReturn + .05);
            if (motion && now < replantEnd + .3) DrawReplantWalk(dc, now);
            if (sowing && now - sowAt >= HomeDeparture && now >= replantEnd)
            {
                string? mood = null;
                foreach (var piece in model.Pieces)
                    if (piece.StartS <= gardener) mood = piece.Sign; else break;
                Walker(dc, X(gardener), Ground, now, gardener < pieceEnd || now - speakerAt < .8, mood);
            }
            if (home is Point house && inFlight && homeState.Away)
            {
                Point start = sowFlight ? new(Left, Ground - 9) : final ? new(mowFrom, Ribbon - 8.5) : new(Left, Ground - 9);
                Point end = sowFlight ? new(X(gardener), Ground - 9) : final ? new(mowTo, Ribbon - 8.5) : noSpeech ? new(X(model.Position), Ground - 8.5) : new(Left, Ground + 6);
                if (leaving) DrawHomeFlight(dc, house, start, homeState.Flight, 16);
                else DrawHomeFlight(dc, end, house, homeState.Flight, final ? 80 : 24);
            }
            if (editing != null && now - editAt < 1.2)
            {
                double p = Unit((now - editAt) / 1.2);
                double gx = Left + editing.X - 7;
                Walker(dc, Mix(gx < ActualWidth / 2 ? -25 : ActualWidth + 25, gx, Ease(Math.Min(p * 4, (1 - p) * 4))), Ground, now, p < .3 || p > .75, WorkSigns.Sure);
            }
        }
        if (!Embedded && final && !failed && model.Received > 0)
            dc.DrawRoundedRectangle(Accent, null, new Rect(Left - 3, Ground - 3, 6, 32), 3, 3);
        if (!Embedded && status.Length > 0) Text(dc, status, Left, 2, 11);
    }

    private void WaitingDaisy(DrawingContext dc)
    {
        if (Home == null) Daisy(dc, Left, Ground - 9, 8, [Accent], 24);
    }

    private static bool HasUnknown(GardenMark mark)
    {
        foreach (var piece in mark.Pieces)
            if (piece.Sign == WorkSigns.Unknown || piece.Speaker == null && (piece.Speakers == null || piece.Speakers.Length == 0)) return true;
        return false;
    }

    private static bool SamePlace(GardenMark a, GardenMark b)
    {
        foreach (var p in a.Pieces)
            foreach (var q in b.Pieces)
                if (p.StartS == q.StartS) return true;
        return false;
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

    private void DrawMark(DrawingContext dc, GardenMark mark, double x, double y, double visibility, double now, bool stem = true)
    {
        var colors = new Brush[Math.Max(1, mark.Speakers.Count)];
        colors[0] = Muted;
        for (int i = 0; i < mark.Speakers.Count; i++) colors[i] = ColorFor(mark.Speakers[i]);
        if (stem) Line(dc, colors[0], .8, new(x, Ground), new(x, y));
        if (mark.Sign == WorkSigns.Unknown)
        {
            var people = Speakers;
            int count = Math.Clamp(people.Length, 1, 5);
            dc.DrawRectangle(null, Pen(Muted), new Rect(x - count * 1.8, y + 1, count * 3.6, 4));
            for (int i = 0; i < count; i++)
            {
                var brush = people.Length == 0 ? Muted : ColorFor(people[(i + (people.Length > 5 ? (int)(now * 2) : 0)) % people.Length]);
                Daisy(dc, x + (i - (count - 1) / 2.0) * 3.6, y, 2.1 * visibility, [brush], 8);
            }
        }
        else if (mark.Sign == WorkSigns.Manual)
        {
            Line(dc, colors[0], 1, new(x, y + 4), new(x, y - 5), new(x + 6, y - 3), new(x, y));
        }
        else
        {
            Daisy(dc, x, y, 5 * visibility, colors, 12);
            if (mark.Sign == WorkSigns.Overlap && HasUnknown(mark)) dc.DrawEllipse(Muted, null, new(x, y), 1.4, 1.4);
            foreach (int id in mark.Speakers)
                if (Math.Abs(id) > 6)
                {
                    int count = 1 + (Math.Abs(id) - 7) / 6 % 5;
                    for (int i = 0; i < count; i++)
                    {
                        double angle = i * Math.Tau / count;
                        dc.DrawEllipse(Ink, null, new(x + Math.Cos(angle) * (count == 1 ? 0 : 1.7), y + Math.Sin(angle) * (count == 1 ? 0 : 1.7)), .65, .65);
                    }
                }
            if (mark.Sign == WorkSigns.Weak) Text(dc, "?", x + 5, y - 9, 9);
        }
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
        int pose = model.DriverPose;
        double hx = pose == 1 || noSpeech ? -12 : 1;
        dc.DrawEllipse(null, Pen(Ink, 1.1), new(hx, -24), 2.6, 2.6);
        Line(dc, Ink, 1.1, new(hx - 3, -25), new(hx + 4, -25));
        Line(dc, Ink, 1.1, new(hx - 3, -17), new(hx, -21), new(hx + 4, -17));
        if (noSpeech) Line(dc, Ink, 1, new(hx - 9, -23), new(hx - 6, -19), new(hx, -21), new(hx + 6, -19), new(hx + 9, -23));
        if ((pose == 2 || Now - extinguishAt < .45) && !noSpeech)
        {
            double extinguish = pose == 2 ? 0 : Ease((Now - extinguishAt) / .45);
            Line(dc, Muted, .8, new(hx + 1, -22), new(hx + 5, -23 + 9 * extinguish));
            dc.PushOpacity(1 - extinguish);
            dc.DrawEllipse(Accent, null, new(hx + 5, -23 + 9 * extinguish), .7, .7);
            for (int i = 0; i < 3; i++)
            {
                double p = ((busy ? lastFrame : Now) + i * .4) % 1.2 / 1.2;
                dc.PushOpacity(Math.Sin(p * Math.PI) * .55);
                dc.DrawEllipse(null, Pen(Muted, .5), new(hx + 6 + p * 3, -27 - p * 12), 1 + p * 2, .6 + p);
                dc.Pop();
            }
        }
        if ((pose == 2 || Now - extinguishAt < .45) && !noSpeech) dc.Pop();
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

    private void DrawReplantWalk(DrawingContext dc, double now)
    {
        if (replants.Count == 0) return;
        double fromX = replantStartX, fromT = replantFrom;
        foreach (var step in replants)
        {
            if (now < step.Arrive)
            {
                double p = Ease((now - fromT) / Math.Max(.01, step.Arrive - fromT));
                Walker(dc, Mix(fromX, step.X, p), Ground, now, true, null);
                return;
            }
            if (now < step.ThinkEnd) { Walker(dc, step.X, Ground, now, false, null, GardenerPose.Think); return; }
            if (now < step.PlantEnd) { Walker(dc, step.X, Ground, now, false, WorkSigns.Sure, GardenerPose.Dig); return; }
            (fromX, fromT) = (step.X, step.PlantEnd);
        }
        // Done: without the sowing walk the gardener leaves to the left.
        if (!sowing) { dc.PushOpacity(1 - Ease((now - replantEnd) / .3)); Walker(dc, fromX, Ground, now, false, WorkSigns.Sure); dc.Pop(); }
    }

    private enum GardenerPose { Stand, Think, Dig }

    private void Walker(DrawingContext dc, double x, double ground, double now, bool moving, string? emotion, GardenerPose pose = GardenerPose.Stand)
    {
        double step = moving ? Math.Sin(now * 18) * 3 : 0;
        dc.PushTransform(new TranslateTransform(x, ground));
        // Thinking: the head goes down a little, a hand to the chin, three dots run.
        double nod = pose == GardenerPose.Think ? 1.2 : pose == GardenerPose.Dig ? 2 : 0;
        dc.DrawEllipse(null, Pen(Ink, 1.2), new(nod * .5, (moving ? -13 : -12) + nod), 3.5, 3.8);
        dc.DrawEllipse(Ink, null, new(1.2 + nod * .5, -14 + nod), .55, .55);
        dc.PushTransform(new TranslateTransform(nod * .5, nod));
        dc.DrawGeometry(null, Pen(Ink, .8), emotion == WorkSigns.Sure ? SureFace : emotion == WorkSigns.Weak ? WeakFace : ListeningFace);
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
        else Line(dc, Accent, 1.2, new(-8, -5), new(-3, -8), new(0, -8), new(3, -7), new(4, moving ? -5 : -11));
        dc.DrawRectangle(null, Pen(Accent), new Rect(-23, -6, 13, 5));
        dc.DrawEllipse(null, Pen(Accent), new(-20, -1), 1.5, 1.5);
        dc.DrawEllipse(null, Pen(Accent), new(-12, -1), 1.5, 1.5);
        Line(dc, Accent, 1, new(-10, -5), new(-8, -5));
        DrawBoxFlowers(dc, -21, -7);
        if (pose != GardenerPose.Stand) { }
        else if (!moving && !busy) Text(dc, "…", 4, -25, 10);
        else if (emotion == WorkSigns.Weak) Text(dc, "?", 4, -25, 10);
        else if (emotion == WorkSigns.Unknown)
        {
            for (int i = 0; i < 3; i++)
            {
                double a = now * 4 + i * Math.Tau / 3;
                double sx = 7 * Math.Cos(a), sy = -14 + 6 * Math.Sin(a);
                Line(dc, Accent, .7, new(sx - 1.5, sy), new(sx + 1.5, sy));
                Line(dc, Accent, .7, new(sx, sy - 1.5), new(sx, sy + 1.5));
            }
        }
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
