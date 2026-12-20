using System.Globalization;
using System.Windows;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip
{
    private Brush Ink => (Brush)FindResource("Ink");
    private Brush Muted => (Brush)FindResource("Muted");
    private Brush Accent => (Brush)FindResource("Accent");
    private static double Unit(double x) => Math.Clamp(x, 0, 1);
    private static double Ease(double x) { x = Unit(x); return x * x * (3 - 2 * x); }
    private static double Mix(double a, double b, double p) => a + (b - a) * p;
    private static Pen Pen(Brush brush, double width = 1) => new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
    private static void Line(DrawingContext dc, Brush brush, double width, params Point[] points)
    {
        for (int i = 1; i < points.Length; i++) dc.DrawLine(Pen(brush, width), points[i - 1], points[i]);
    }
    private static void Path(DrawingContext dc, Brush brush, double width, string data) =>
        dc.DrawGeometry(null, Pen(brush, width), Geometry.Parse(data));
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
        var now = Now;
        bool motion = Animate;
        double age = finishAt >= 0 ? now - finishAt : -1;
        double returnProgress = Ease((age - .61) / 2.1);
        double wave = Unit((age - 3.35) / .65);
        bool final = ready || !motion;
        double sweep = motion && final ? Unit((now - toggleAt) / 1.6) : 1;
        double progress = model.Duration > 0 ? model.Position / model.Duration : 0;
        double ribbonProgress = final ? 1 : returnProgress;
        var marks = GardenLayout.Place(model.Pieces.Where(p => final || p.StartS <= gardener).ToArray(),
            model.Duration, Span, 19);
        Line(dc, Muted, .6, new(Left, Ground), new(Left + Span, Ground));
        int bars = Math.Max(1, (int)(Span / 2));
        for (int i = 0; i < bars; i++)
        {
            double fraction = (i + .5) / bars;
            int index = Math.Min(GardenModel.Count - 1, (int)(fraction * GardenModel.Count));
            if (fraction > progress || index >= model.Received) continue;
            double x = Left + Span * fraction;
            double height = model.Peak(index) * (Embedded ? 48 : 20);
            double position = fraction * model.Duration;
            int? speaker = final && ReadyVoice != null ? ReadyVoice(position)
                : model.Pieces.LastOrDefault(p => p.StartS <= position && p.EndS >= position)?.Speaker;
            Brush brush = SpeakerBrush.Find(speaker);
            double rise = stopped ? 0 : final ? 1 : Ease((wave - fraction) * 5);
            double baseY = Mix(Ground, Ground + 13, rise);
            double shake = sweep < 1 ? Math.Sin((sweep - fraction) * 35) * Math.Max(0, 1 - Math.Abs(sweep - fraction) * 6) : 0;
            if (rise < 1)
            {
                double crest = motion && now - revisedAt < .65 ? Math.Max(0, 1 - Math.Abs((now - revisedAt) / .65 - fraction) * 5) : 0;
                Line(dc, brush, 1.5, new(x, Ground), new(x, Ground + model.Depth(index) * (1 - rise) + 2 * crest));
            }
            if (rise > 0)
            {
                double tip = Mix(0, height, rise);
                if (tip < .6) dc.DrawEllipse(brush, null, new(x, baseY), .65, .65);
                else
                {
                    double bend = tip < 5 ? 0 : Math.Clamp((i % 2 == 0 ? .7 : -.7) + shake, -1, 1);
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
            double x = Left + mark.X;
            double f = mark.X / Span;
            double visibility = showSpeakers ? 1 : 0;
            if (sweep < 1) visibility = showSpeakers ? Ease((sweep - f * .7) / .3) : 1 - Ease((sweep - f * .7) / .3);
            if (!final && !busy && age < 0 && planted.TryGetValue(mark.Pieces[0].StartS, out double plantedAt))
                visibility *= Ease((now - plantedAt) / .15);
            if (visibility <= 0) continue;
            double growth = final ? 1 : Ease((ribbonProgress - (1 - f)) * 8);
            double y = Mix(Ground - 10, (Embedded ? 48 - mark.Level * 12 : Ribbon - mark.Level * 16), growth);
            y = Mix(Ground, y, visibility);
            if (motion && now - revisedAt < .65 && mark.Pieces.Any(p => changed.Contains(p)))
                y += 6 * Math.Sin(Math.PI * Unit((now - revisedAt) / .65));
            var displayed = mark;
            if (motion && editing != null && editing.Pieces.Any(p => mark.Pieces.Any(q => q.StartS == p.StartS)) && now - editAt < 1.2)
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
            if (final && visibility > .5) hits.Add((mark, new Rect(x - 10, y - 9, 20, 18)));
        }

        if (!motion && (!started || stopped && !ready)) WaitingDaisy(dc);
        if (motion)
        {
            if ((stopped && !ready) || !started)
                WaitingDaisy(dc);
            else if (!ready)
            {
                double intro = resume ? 1 : Ease((now - opened - .12) / .9);
                double x = X(model.Position);
                if (intro < 1) x += 32 * Math.Sin(Math.PI * intro);
                double theta = (x - Left) / 8.5;
                double depth = busy || noSpeech ? -2.5 : model.Depth((int)(progress * 999));
                if (age >= 0 && noSpeech)
                    Tractor(dc, x, Ground, theta, -2.5, 1, false, false);
                else if (age >= 0)
                {
                    if (age < 3.35)
                    {
                        double tx = Mix(Left + Span, Left, returnProgress);
                        double gy = Mix(Ground, Ribbon, Ease(age / .43)) + 21 * Ease((age - 2.71) / .45);
                        double fold = Ease((age - 2.95) / .4);
                        Tractor(dc, tx, gy, theta, -2.5, 1 - fold, true, age >= .25);
                        if (age < .25) Walker(dc, Mix(X(gardener), tx + 8, Ease(age / .25)), Ground, now, true, WorkSigns.Sure);
                        if (age >= .61 && age < 2.71) Water(dc, tx - 12, gy, now);
                        if (fold > 0) Daisy(dc, Mix(tx + 10, Left, fold), gy - 9, 8, [Accent], 24);
                    }
                    else
                    {
                        Daisy(dc, Left, Mix(Ground - 9, Ground + 6, wave), 7 * (1 - wave), [Accent], 24);
                        dc.DrawRoundedRectangle(Accent, null, new Rect(Left - 3 * wave, Ground - 3, 6 * wave, 32 * wave), 3 * wave, 3 * wave);
                    }
                }
                else
                {
                    Tractor(dc, x, Ground, theta, depth, intro, false, false);
                    if (intro > .2)
                    {
                        var emotion = model.Pieces.LastOrDefault(p => p.StartS <= gardener)?.Sign;
                        double gx = X(gardener);
                        if (intro < .85)
                        {
                            dc.PushOpacity(Ease((intro - .2) / .65));
                            Walker(dc, gx, Ground, now, false, emotion);
                            dc.Pop();
                        }
                        else Walker(dc, gx, Ground, now, !busy && now - speakerAt < .8, emotion);
                    }
                    else Daisy(dc, x - 8 * intro, Ground - 9, 8, [Accent], 24);
                }
            }
            if (final && sweep < 1)
            {
                double tx = Left + Span * sweep;
                Tractor(dc, tx, Ribbon, tx / 8.5, -2.5, 1, false, showSpeakers, !showSpeakers);
                if (showSpeakers) Water(dc, tx - 12, Ribbon, now);
            }
            if (editing != null && now - editAt < 1.2)
            {
                double p = Unit((now - editAt) / 1.2);
                double gx = Left + editing.X - 7;
                Walker(dc, Mix(gx < ActualWidth / 2 ? -25 : ActualWidth + 25, gx, Ease(Math.Min(p * 4, (1 - p) * 4))), Ground, now, p < .3 || p > .75, WorkSigns.Sure);
            }
        }
        if (!Embedded && final && model.Received > 0)
            dc.DrawRoundedRectangle(Accent, null, new Rect(Left - 3, Ground - 3, 6, 32), 3, 3);
        if (status.Length > 0)
        {
            if (Embedded) dc.PushTransform(new ScaleTransform(1, 3, Left, 2));
            Text(dc, status, Left, 2, Embedded ? 9 : 11);
            if (Embedded) dc.Pop();
        }
    }

    private void WaitingDaisy(DrawingContext dc)
    {
        if (Embedded) dc.PushTransform(new ScaleTransform(1, 3, Left, Ground - 9));
        Daisy(dc, Left, Ground - 9, 8, [Accent], 24);
        if (Embedded) dc.Pop();
    }

    private static void Daisy(DrawingContext dc, double x, double y, double radius, IReadOnlyList<Brush> colors, int count)
    {
        if (radius <= 0) return;
        for (int i = 0; i < count; i++)
        {
            double a = i * Math.Tau / count;
            double r = radius * (.86 + .14 * Math.Cos(a * 3));
            Line(dc, colors[i % colors.Count], Math.Max(.65, radius / 7),
                new(x + Math.Cos(a) * radius * .57, y + Math.Sin(a) * radius * .57),
                new(x + Math.Cos(a) * r, y + Math.Sin(a) * r));
        }
    }

    private void DrawMark(DrawingContext dc, GardenMark mark, double x, double y, double visibility, double now)
    {
        var colors = mark.Speakers.Select(s => SpeakerBrush.Find(s)).DefaultIfEmpty(Muted).ToArray();
        Line(dc, colors[0], .8, new(x, Ground), new(x, y));
        if (Embedded) dc.PushTransform(new ScaleTransform(.7, 2.1, x, y));
        if (mark.Sign == WorkSigns.Unknown)
        {
            var people = Speakers;
            int count = Math.Clamp(people.Length, 1, 5);
            dc.DrawRectangle(null, Pen(Muted), new Rect(x - count * 1.8, y + 1, count * 3.6, 4));
            for (int i = 0; i < count; i++)
            {
                var brush = people.Length == 0 ? Muted : SpeakerBrush.Find(people[(i + (people.Length > 5 ? (int)(now * 2) : 0)) % people.Length]);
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
            if (mark.Sign == WorkSigns.Weak) Text(dc, "?", x + 5, y - 9, 9);
        }
        if (Embedded) dc.Pop();
    }

    private void Tractor(DrawingContext dc, double x, double ground, double angle, double depth, double reveal, bool reverse, bool passenger, bool mower = false)
    {
        dc.PushTransform(new TranslateTransform(x, ground));
        if (Embedded) dc.PushTransform(new ScaleTransform(.65, 1.95));
        if (reverse) dc.PushTransform(new ScaleTransform(-1, 1));
        dc.PushOpacity(reveal);
        Path(dc, Accent, 1.6, "M-10,-10 Q-10,-19 0,-19 Q8,-19 10,-11 M-6,-19 V-27 Q-6,-29 -3,-29 H6 Q9,-29 9,-26 V-17 M-10,-29 Q1,-31 12,-29 M7,-26 V-20 M10,-17 H18 Q23,-17 23,-12 V-7 H10 M20,-14 V-10 M15,-17 V-23 Q15,-25 17,-25 H18");
        dc.DrawEllipse(null, Pen(Accent, 1.3), new(19, -5), 4.5, 4.5);
        for (int i = 0; i < 4; i++)
        {
            double a = angle + i * Math.Tau / 4;
            Line(dc, Accent, .9, new(19, -5), new(19 + 3.5 * Math.Cos(a), -5 + 3.5 * Math.Sin(a)));
        }
        double d = Math.Clamp(depth, -2.5, 12);
        double phi = Math.PI - Math.Asin(Math.Clamp((10 + d) / Math.Sqrt(388), -1, 1)) - Math.Atan2(18, -8);
        if (mower)
            Path(dc, Accent, 1.4, "M23,-7 L29,-3 H35 M23,-3 H35 M23,-3 V0 M26,-3 V0 M29,-3 V0 M32,-3 V0 M35,-3 V0");
        else
        {
            dc.PushTransform(new TranslateTransform(-7, -10));
            dc.PushTransform(new RotateTransform(phi * 180 / Math.PI));
            Path(dc, Accent, 1.5, "M0,0 L-5,2 L-8,-1 M-5,2 L-8,18 M-5,13 Q-4,17 -8,18 L-4,14");
            dc.Pop(); dc.Pop();
        }
        int pose = model.DriverPose;
        double hx = pose == 1 || noSpeech ? -12 : 1;
        dc.DrawEllipse(null, Pen(Ink, 1.1), new(hx, -24), 2.6, 2.6);
        Line(dc, Ink, 1.1, new(hx - 3, -25), new(hx + 4, -25));
        Line(dc, Ink, 1.1, new(hx - 3, -17), new(hx, -21), new(hx + 4, -17));
        if (noSpeech) Line(dc, Ink, 1, new(hx - 9, -23), new(hx - 6, -19), new(hx, -21), new(hx + 6, -19), new(hx + 9, -23));
        if (pose == 2 && !noSpeech)
        {
            Line(dc, Muted, .8, new(hx + 1, -22), new(hx + 5, -23));
            dc.DrawEllipse(Accent, null, new(hx + 5, -23), .7, .7);
            for (int i = 0; i < 3; i++)
            {
                double p = ((busy ? lastFrame : Now) + i * .4) % 1.2 / 1.2;
                dc.PushOpacity(Math.Sin(p * Math.PI) * .55);
                dc.DrawEllipse(null, Pen(Muted, .5), new(hx + 6 + p * 3, -27 - p * 12), 1 + p * 2, .6 + p);
                dc.Pop();
            }
        }
        if (passenger)
        {
            dc.DrawEllipse(null, Pen(Ink), new(-4, -24), 2.6, 2.6);
            dc.DrawRectangle(null, Pen(Accent, 1.1), new Rect(-27, -7, 14, 5));
            Line(dc, Accent, 1, new(-13, -5), new(-8, -8));
            dc.DrawEllipse(null, Pen(Accent), new(-24, -2), 1.7, 1.7);
            dc.DrawEllipse(null, Pen(Accent), new(-16, -2), 1.7, 1.7);
            for (int i = 0; i < 3; i++) Daisy(dc, -24 + i * 4, -8, 2, [SpeakerBrush.Find(i + 1)], 8);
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
        if (Embedded) dc.Pop();
        dc.Pop();
    }

    private void Walker(DrawingContext dc, double x, double ground, double now, bool moving, string? emotion)
    {
        double step = moving ? Math.Sin(now * 18) * 3 : 0;
        dc.PushTransform(new TranslateTransform(x, ground));
        if (Embedded) dc.PushTransform(new ScaleTransform(.65, 1.95));
        dc.DrawEllipse(null, Pen(Ink, 1.2), new(0, -13), 3.5, 3.8);
        dc.DrawEllipse(Ink, null, new(1.2, -14), .55, .55);
        Path(dc, Ink, .8, emotion == WorkSigns.Sure ? "M-1,-12 Q1,-10 2,-12" : "M-1,-12 H2");
        Line(dc, Accent, 1.4, new(0, -9), new(0, -4), new(-2 - step, 0));
        Line(dc, Accent, 1.4, new(0, -4), new(2 + step, 0));
        Line(dc, Accent, 1.2, new(-8, -5), new(-3, -8), new(0, -8), new(3, -7), new(4, moving ? -5 : -11));
        dc.DrawRectangle(null, Pen(Accent), new Rect(-23, -6, 13, 5));
        dc.DrawEllipse(null, Pen(Accent), new(-20, -1), 1.5, 1.5);
        dc.DrawEllipse(null, Pen(Accent), new(-12, -1), 1.5, 1.5);
        Line(dc, Accent, 1, new(-10, -5), new(-8, -5));
        for (int i = 0; i < 3; i++) Daisy(dc, -21 + i * 4, -7, 2, [SpeakerBrush.Find(i + 1)], 8);
        if (!moving && !busy) Text(dc, "…", 4, -25, 10);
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
        if (Embedded) dc.Pop();
        dc.Pop();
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
