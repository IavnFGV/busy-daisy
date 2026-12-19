namespace HandySteno.Overlay;

public enum DownloadArrow { Pale, Outline }
public enum DownloadFill { Tip, Top }
public enum DownloadState { Running, Paused, Interrupted, Done }

internal readonly record struct DownloadPoint(double X, double Y);
internal readonly record struct DownloadClip(double Left, double Top, double Right, double Bottom);
internal sealed record DownloadStroke(DownloadPoint[][] Paths, int Ink, double Width, double Opacity,
    DownloadClip[]? Clip = null);

/// <summary>Normalized canvas geometry from the selected previews in design/download.html.</summary>
internal sealed partial class DownloadShape(DownloadArrow arrow, DownloadFill fill)
{
    private const int Bars = 24, Tail = Bars, Count = 72;
    private const double TailPlace = 15.0 / Bars, Intro = 2.8, Pickup = .48, Merge = 1.16 - .50, Settle = 1.04;
    private const double StickArrives = 1.40, Fold = .30, StickFill = .08, StickFlight = .24;
    private const double Finish = Fold + StickFill + StickFlight, UnfoldAt = StickArrives + StickFill;
    private const double TipY = .458 + .052, StemTop = TipY + (-.62 - .51), WingX = .46, WingY = TipY + (.05 - .51);
    private const double TipWidth = .077, Radius = TipWidth / 2, NozzleY = TipY + Radius, FillTop = StemTop - Radius;
    private const double OutlineWidth = .028, RimClose = .135, WingClose = .087, Rim = Radius + .025 + OutlineWidth / 2;
    private const double DropWidth = .060, DropHalf = DropWidth * .60, DropSpeed = 4.2, DropRetry = .012;
    private const double TopWidth = .031, TopHalf = .010, TopGate = -.75, TopSpeed = 5.3;
    private const double Width = .036, StickShare = 1.0 / 6, Tau = Math.Tau;
    private const int RimTop = 5, Slices = 2048;

    private readonly record struct Ray(double X, double Y, double A, double H, double Width);
    private readonly record struct Piece(int Group, double Parent, double Offset);
    private readonly record struct Arm(double X, double Dy, double Length, double A);
    private readonly record struct Motion(double Y, double Band);
    private readonly record struct Sample(double X, double Y, double A, double Distance);
    private sealed record Route(Sample[] Points, double Approach = 0)
    {
        public double Length => Points[^1].Distance;
    }
    private sealed record Drop(double A, Ray Home, Route Route);
    private sealed record TopDrop(Drop Drop, int Turn, double Depart, Route Route)
    {
        public double Enter, Join, Land;
    }
    private sealed record Flight(int End, Route Route, double Start, double Arrive)
    {
        public double Progress(double time) => Clamp((time - Start) / (Arrive - Start));
    }

    private static readonly double[] Angles = Enumerable.Range(0, Bars + 1)
        .Select(i => Tau * ((TailPlace + (double)i / Bars) % 1)).ToArray();
    private static readonly Ray[] Seats = Angles.Select((a, i) => i == Tail
        ? Radial(a, 1.12, 1.26, .10) : Radial(a, 1 - (.15 + .19 * Math.Pow(.5 + .5 * Math.Cos(3 * a), 1.3)), 1, .10)).ToArray();
    private static readonly Piece[] Pieces = Enumerable.Range(0, Count).Select(i =>
    {
        var child = i % 3;
        var group = (i / 3 + (child == 2 ? 1 : 0)) % Bars;
        return new Piece(group, Angles[group], (child == 2 ? -1 : child) * Tau / Count);
    }).ToArray();
    private static readonly Arm[] Arms = new[] { (0.0, -.62), (-.46, .05), (.46, .05) }.Select(point =>
    {
        var (x, y) = (point.Item1, point.Item2 - .51);
        return new Arm(x, y, Length(x, y), Math.Atan2(y, x));
    }).ToArray();
    private static readonly double[] FillAreas = MakeFillAreas();
    private static readonly double StickLength = TipY - Radius - FillEdge(1 - StickShare);
    private static readonly Ray Stick = new(0, TipY - StickLength / 2, Math.PI / 2, StickLength / 2, TipWidth);
    private static readonly Ray StickCore = Stick with { Y = TipY - StickLength / 4, H = StickLength / 4 };
    private static readonly Drop[] Drops = Pieces.Select(piece =>
    {
        var home = Home(piece);
        var a = piece.Parent + piece.Offset;
        return new Drop(a, home, VesselRoute(a, home));
    }).ToArray();
    private static readonly (TopDrop[] Drops, double LastLand, int Capacity) Top = MakeTopIntro();

    private readonly List<Flight> flights = [];
    private double elapsed, live, clock, next, foldAt = double.PositiveInfinity, foldDip;
    private int sent, landed;

    public bool Moving(DownloadState state) =>
        state == DownloadState.Running || state == DownloadState.Done && (sent < Count || elapsed < Intro) ||
        flights.Count > 0 || double.IsFinite(foldAt) && clock < foldAt + Finish + Settle ||
        state == DownloadState.Paused && fill == DownloadFill.Tip && elapsed > 0 && elapsed < Intro;

    public bool Recheck(double? share, DownloadState state, bool visible, RayMotion policy)
    {
        var still = !policy.Allows(RayRole.Morph);
        if (still || !visible && state == DownloadState.Done) JumpTo(share, state);
        return !still && visible && Moving(state);
    }

    public void Advance(double dt, double? share, DownloadState state)
    {
        var running = state == DownloadState.Running;
        var complete = state == DownloadState.Done;
        var goal = Quota(Share(share, state));
        if (goal < sent)
        {
            sent = landed = goal;
            flights.Clear();
            foldAt = double.PositiveInfinity;
            next = clock;
        }
        if (running || complete || state == DownloadState.Paused && fill == DownloadFill.Tip)
        {
            elapsed += dt;
            dt = Math.Min(dt, elapsed - Intro);
            if (dt <= 0) return;
        }
        else if (elapsed < Intro) return;

        var start = clock;
        var until = start + dt;
        while (true)
        {
            var contact = flights.Count == 0 ? double.PositiveInfinity : flights[0].Arrive;
            var launch = (running || complete) && sent < goal && flights.Count < 3
                ? Math.Max(clock, next) : double.PositiveInfinity;
            var time = Math.Min(contact, launch);
            if (time > until) break;
            clock = time;
            if (time == contact)
            {
                landed = flights[0].End;
                flights.RemoveAt(0);
                if (landed == Count)
                    (foldAt, foldDip) = (time, Pose(live + (running ? time - start : 0)).Y);
            }
            else
            {
                var end = sent + (goal - sent + 3) / 4;
                var route = Drops[end - 1].Route;
                var arrive = Math.Max(time + Math.Max(.22, route.Length / DropSpeed),
                    flights.Count == 0 ? double.NegativeInfinity : flights[^1].Arrive + .001);
                var candidate = new Flight(end, route, time, arrive);
                next = time + DropRetry;
                if (flights.All(flight => Clear(flight, candidate)))
                {
                    flights.Add(candidate);
                    sent = end;
                }
            }
        }
        clock = until;
        if (running) live += dt;
    }

    public void JumpTo(double? share, DownloadState state)
    {
        elapsed = Intro;
        var part = Share(share, state);
        clock = part > 0 ? .15 : 0;
        live = next = foldDip = 0;
        sent = landed = Quota(part);
        foldAt = state == DownloadState.Done ? clock - Finish - Settle - 1 : double.PositiveInfinity;
        flights.Clear();
    }

    public IReadOnlyList<DownloadStroke> Frame(double? share, DownloadState state, bool still,
        double minWidth, int from, int to, int rest)
    {
        var drawing = new Drawing(from, to, rest, minWidth);
        var part = Share(share, state);
        if (still ? state == DownloadState.Done : clock >= foldAt + Finish)
        {
            Shake(drawing, still ? Settle : Math.Min(Settle, clock - foldAt - Finish));
            return drawing.Strokes;
        }
        if (!still && elapsed < Intro)
        {
            DrawIntro(drawing, elapsed);
            return drawing.Strokes;
        }

        var age = Math.Max(0, clock - foldAt);
        var flight = Clamp((age - Fold - StickFill) / StickFlight);
        var profile = Ease(flight);
        var arrival = still ? Quota(part) : landed;
        var batch = 0;
        for (var i = 0; i < Count; i++)
        {
            var drop = Drops[i];
            var home = profile == 0 ? drop.Home : Home(Pieces[i], profile: profile);
            if (!still && batch < flights.Count && i == flights[batch].End) batch++;
            var lit = i < arrival ? 1 : !still && batch < flights.Count ? Dock(flights[batch].Progress(clock)) : 0;
            drawing.Stroke(home, Mix(rest, drawing.At(drop.A), lit), Lerp(.35, 1, lit));
        }

        var tint = drawing.At(Angles[Tail]);
        var folded = Clamp(age / Fold);
        var motion = Pose(still ? 0 : live);
        if (age >= Fold + StickFill)
            drawing.Stroke(Fly(Stick, Seats[Tail], profile), tint, minimum: Lerp(0, minWidth, profile));
        else if (age >= Fold)
        {
            var level = Stick.H + Stick.Width / 2;
            var edge = Stick.Y + Lerp(level, -level, Ease(Clamp((age - Fold) / StickFill)));
            drawing.Stroke(Stick, rest, .35, 0, Above(edge));
            drawing.Stroke(Stick, tint, minimum: 0, clip: Below(edge));
        }
        else
        {
            if (clock >= foldAt) motion = motion with { Y = foldDip * (1 - Ease(folded)) };
            DrawVessel(drawing, motion, folded, still ? part : part * Ease(Clamp(clock / .15)), closing: age > 0);
        }
        if (!still)
            foreach (var drop in flights) DrawDrop(drawing, Drops[drop.End - 1], drop.Progress(clock));
        return drawing.Strokes;
    }

    private static double Share(double? value, DownloadState state) =>
        state == DownloadState.Done ? 1 : Math.Min(1 - 1e-8, Clamp(value ?? 0));
    private static int Quota(double share) => (int)Math.Floor(share * Count + 1e-9);
    private static double Clamp(double x) => Math.Clamp(x, 0, 1);
    private static double Lerp(double a, double b, double x) => a + (b - a) * x;
    private static double Ease(double x) => x * x * (3 - 2 * x);
    private static double Dock(double p) => Ease(Clamp((p - .81) / .19));
    private static double Length(double x, double y) => Math.Sqrt(x * x + y * y);
    private static double Turn(double from, double to) => (to - from + 9 * Math.PI / 2) % Math.PI - Math.PI / 2;
    private static double BranchWidth(double spread) => Lerp(.10, Width, Ease(Clamp(spread * 1.65)));
    private static double BranchOpacity(Piece piece, double spread) => piece.Offset == 0 ? 1 : Ease(Clamp(spread / .36));
    private static Motion Pose(double seconds)
    {
        var phase = seconds % 1.6;
        return new(.045 * Math.Pow(Math.Sin(Math.PI * Clamp(phase / 1.08)), 2), Lerp(-.84, .74, Clamp(phase / 1.16)));
    }

    private static Ray Radial(double a, double inner, double outer, double width)
    {
        var mid = (inner + outer) / 2;
        return new(Math.Sin(a) * mid, -Math.Cos(a) * mid, a - Math.PI / 2, (outer - inner) / 2, width);
    }

    private static Ray Morph(Ray a, Ray b, double p) =>
        new(Lerp(a.X, b.X, p), Lerp(a.Y, b.Y, p), a.A + Turn(a.A, b.A) * p, Lerp(a.H, b.H, p), Lerp(a.Width, b.Width, p));

    private static Ray Fly(Ray start, Ray end, double p)
    {
        var ray = Morph(start, end, p);
        var bend = .26 * Math.Sin(Math.PI * p);
        return ray with { X = ray.X - (end.Y - start.Y) * bend, Y = ray.Y + (end.X - start.X) * bend };
    }

    private static Ray Home(Piece piece, double width = Width, double spread = 1, double profile = 0) =>
        Radial(piece.Parent + piece.Offset * spread, Lerp(.76, 1 - 2 * Seats[piece.Group].H, profile), Lerp(.97, 1, profile), width);

    private static void Shake(Drawing drawing, double age)
    {
        var spread = 1 - Ease(Clamp(age / Merge));
        var homes = Seats.Select((seat, i) =>
        {
            var offset = (i == Tail ? 0 : (double)i / Bars) * .28;
            var t = Math.Max(0, age - offset);
            var wave = .115 * Math.Exp(-5 * t) * Math.Sin(22 * t) * (1 - Ease(Clamp((age - .72) / (Settle - .72))));
            return seat with { X = seat.X + Math.Sin(Angles[i]) * wave, Y = seat.Y - Math.Cos(Angles[i]) * wave, H = seat.H + .27 * wave };
        }).ToArray();
        foreach (var piece in Pieces)
        {
            var home = homes[piece.Group];
            var turn = piece.Offset * spread;
            var (sin, cos) = Math.SinCos(turn);
            drawing.Stroke(new(home.X * cos - home.Y * sin, home.Y * cos + home.X * sin, home.A + turn, home.H, BranchWidth(spread)),
                drawing.At(piece.Parent + turn), BranchOpacity(piece, spread));
        }
        drawing.Stroke(homes[Tail], drawing.At(Angles[Tail]));
    }

    private void DrawIntro(Drawing drawing, double time)
    {
        var split = Ease(Clamp((time - Pickup) / Merge));
        var tint = drawing.At(Angles[Tail]);
        var received = 0.0;
        if (fill == DownloadFill.Top)
        {
            for (var i = 0; i < Count; i++) DrawHome(i, time < Top.Drops[i].Depart ? 1 : 0);
            received = Top.Drops.Count(drop => time >= drop.Land);
        }
        else
        {
            const int batch = Count / 12;
            for (var first = 0; first < Count;)
            {
                var end = first == 0 ? (int)(Count * StickShare) : first + batch;
                var start = first == 0 ? StickArrives : Lerp(UnfoldAt, Intro, (first / batch - 2) / 10.0);
                var arrive = Lerp(UnfoldAt, Intro, (end / batch - 2) / 10.0);
                var p = 1 - Clamp((time - start) / (arrive - start));
                var lit = Dock(p);
                received += (end - first) * (1 - Ease(Clamp(p / .16)));
                for (var i = first; i < end; i++) DrawHome(i, lit);
                if (p is > 0 and < 1) DrawDrop(drawing, Drops[end - 1], p);
                first = end;
            }
        }
        if (time < StickArrives)
        {
            var lift = Ease(Clamp((time - (Pickup + Merge)) / (StickArrives - (Pickup + Merge))));
            drawing.Stroke(Fly(StickCore, Seats[Tail], 1 - lift), tint, minimum: 0);
        }
        else if (time <= UnfoldAt)
        {
            if (fill == DownloadFill.Top)
            {
                var p = Ease(Clamp((time - StickArrives) / StickFill));
                drawing.Stroke(Morph(StickCore, Stick, p), Mix(tint, drawing.Rest, p), Lerp(1, .35, p), 0);
            }
            else drawing.Stroke(Morph(StickCore, Stick, Clamp(received / (Count * StickShare))), tint, minimum: 0);
        }
        else
        {
            var fold = 1 - Clamp((time - UnfoldAt) / Fold);
            var inlet = fill == DownloadFill.Top ? Ease(Clamp((.16 - fold) / .16))
                * (1 - Ease(Clamp((time - Top.LastLand) / .04))) : 0;
            var band = Lerp(-2, Pose(0).Band, Ease(Clamp((time - 2.55) / .25)));
            DrawVessel(drawing, new(0, band), fold, Clamp(1 - received / (fill == DownloadFill.Top ? Top.Capacity : Count)), inlet);
        }
        if (fill == DownloadFill.Top)
            foreach (var drop in Top.Drops)
                if (TopRay(drop, time) is { } ray) drawing.Stroke(ray, drawing.At(drop.Drop.A), minimum: 0);

        void DrawHome(int i, double lit)
        {
            var piece = Pieces[i];
            var home = split == 1 ? Drops[i].Home : Home(piece, BranchWidth(split), split, 1 - split);
            drawing.Stroke(home, Mix(drawing.Rest, drawing.At(piece.Parent + piece.Offset * split), lit),
                Lerp(.35, 1, lit) * BranchOpacity(piece, split));
        }
    }

    private void DrawVessel(Drawing drawing, Motion motion, double fold, double drained, double inlet = 0, bool closing = false)
    {
        var y = TipY + motion.Y;
        var outline = arrow == DownloadArrow.Outline;
        var age = fold * Fold;
        var wingStart = outline ? RimClose : 0;
        var axisStart = outline ? RimClose + WingClose : Fold * .52;
        var wing = 1 - Ease(Clamp((age - wingStart) / (axisStart - wingStart)));
        var axis = 1 - Ease(Clamp((age - axisStart) / (Fold - axisStart)));
        var length = Lerp(StickLength, TipY - StemTop, axis);
        var spread = outline ? 1 - Ease(Clamp(age / RimClose)) : 0;
        double[] extents = [length / (TipY - StemTop), wing, wing];
        var width = outline ? Lerp(Stick.Width, OutlineWidth, axis) : TipWidth;
        var taper = !outline && closing && wing < 1;
        var tint = drawing.At(Angles[Tail]);
        var opacity = outline ? .35 + .20 * axis : .35;
        if (spread > 0)
        {
            var rim = VesselRim(Rim * spread, y);
            var top = (rim.Length - 1) / 2;
            var crown = rim[top - 2].Y;
            drawing.Path([rim], drawing.Rest, width, opacity, inlet > 0 ? Below(crown) : null);
            if (inlet > 0)
                drawing.Path([rim[(top - RimTop - 1)..(top + RimTop + 2)]], drawing.Rest, width, opacity * (1 - inlet), Above(crown));
        }
        else
        {
            drawing.Path(Enumerable.Range(0, Arms.Length).Where(i => extents[i] != 0 && (!taper || i == 0))
                .Select(ArmPath).ToArray(), drawing.Rest, width, opacity);
        }
        if (taper && wing > 0)
            drawing.Path([ArmPath(1), ArmPath(2)], drawing.Rest, width * wing, opacity,
                [new(-2, -2, -width / 2, 2), new(width / 2, -2, 2, 2)]);
        if (drained == 1) return;

        var clip = Below(FillEdge(drained) + motion.Y);
        var fillWidth = Lerp(width, TipWidth, spread);
        for (var i = 0; i < Arms.Length; i++)
        {
            var arm = Arms[i];
            var extent = extents[i];
            for (var start = 0.0; start < extent; start += .09)
            {
                var end = Math.Min(start + .09, extent);
                var mid = (start + end) / 2;
                var ray = new Ray(arm.X * mid, .51 + arm.Dy * mid, arm.A, arm.Length * (end - start) / 2, fillWidth);
                var glow = .32 * Ease(Clamp(1 - Math.Abs(ray.Y - motion.Band) / .20));
                var color = Mix(drawing.At(Tau * TailPlace + .9 * ray.Y), 0xFFFFFF, glow);
                drawing.Stroke(ray with { Y = ray.Y + motion.Y }, Mix(tint, color, axis), minimum: 0, clip: clip);
            }
        }

        DownloadPoint[] ArmPath(int i) => [new(0, y), new(Arms[i].X * extents[i], y + Arms[i].Dy * extents[i])];
    }

    private static DownloadPoint[] VesselRim(double radius, double y)
    {
        var side = new List<DownloadPoint>();
        Arc(0, y + StemTop - TipY, -Math.PI / 2, 0, RimTop);
        side.Add(new(radius, y - (1 + Math.Sqrt(2)) * radius));
        Arc(WingX, y + WingY - TipY, -3 * Math.PI / 4, Math.PI / 4, 10);
        side.Add(new(radius * Math.Sqrt(.5), y + radius * Math.Sqrt(.5)));
        return [..side.Skip(1).Reverse().Select(point => point with { X = -point.X }), ..side];

        void Arc(double x, double cy, double from, double to, int steps)
        {
            for (var i = 0; i <= steps; i++)
            {
                var a = Lerp(from, to, (double)i / steps);
                side.Add(new(x + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
            }
        }
    }

    private static double[] MakeFillAreas()
    {
        var step = (NozzleY - FillTop) / Slices;
        var areas = new double[Slices + 1];
        var left = 0.0;
        for (var i = 1; i <= Slices; i++)
        {
            var y = FillTop + i * step;
            var stem = Half(y, Math.Max(StemTop, Math.Min(TipY, y)));
            var slant = Radius * Math.Sqrt(2);
            var inner = Math.Max(TipY - y - slant, y - TipY);
            var outer = Math.Min(TipY - y + slant, y - TipY + 2 * WingX);
            if (inner > outer) (inner, outer) = (double.PositiveInfinity, double.NegativeInfinity);
            Cap(WingX, WingY);
            Cap(0, TipY);
            var right = 2 * (stem + Math.Max(0, outer - Math.Max(stem, inner)));
            areas[i] = areas[i - 1] + (left + right) * step / 2;
            left = right;

            void Cap(double x, double center)
            {
                if (Math.Abs(y - center) > Radius) return;
                var half = Half(y, center);
                inner = Math.Min(inner, x - half);
                outer = Math.Max(outer, x + half);
            }
        }
        return areas;

        static double Half(double y, double center) => Math.Sqrt(Math.Max(0, Radius * Radius - (y - center) * (y - center)));
    }

    private static double FillEdge(double share)
    {
        if (share <= 0) return FillTop;
        if (share >= 1) return NozzleY;
        var area = share * FillAreas[^1];
        var low = 0;
        var high = Slices;
        while (high - low > 1)
        {
            var mid = (high + low) / 2;
            if (FillAreas[mid] <= area) low = mid;
            else high = mid;
        }
        var fraction = (area - FillAreas[low]) / (FillAreas[high] - FillAreas[low]);
        return FillTop + (low + fraction) * ((NozzleY - FillTop) / Slices);
    }

    private static DownloadClip[] Above(double y) => [new(-2, -2, 2, y)];
    private static DownloadClip[] Below(double y) => [new(-2, y, 2, y + 4)];

    private sealed class Drawing(int from, int to, int rest, double minWidth)
    {
        private readonly int[] ramp = Ramp(from, to);
        public int Rest { get; } = rest;
        public List<DownloadStroke> Strokes { get; } = [];
        public int At(double angle)
        {
            const int count = Bars * 6;
            var index = ((int)Math.Floor(angle / Tau * count + .5) % count + count) % count;
            return ramp[index];
        }

        public void Stroke(Ray ray, int ink, double opacity = 1, double? minimum = null, DownloadClip[]? clip = null)
        {
            if (opacity <= .01) return;
            var dx = Math.Cos(ray.A) * ray.H;
            var dy = Math.Sin(ray.A) * ray.H;
            Path([[new(ray.X - dx, ray.Y - dy), new(ray.X + dx, ray.Y + dy)]], ink,
                Math.Max(ray.Width, minimum ?? minWidth), opacity, clip);
        }

        public void Path(DownloadPoint[][] paths, int ink, double width, double opacity, DownloadClip[]? clip = null) =>
            Strokes.Add(new(paths, ink, width, opacity, clip));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int From, int To), int[]> Ramps = new();
    private static int[] Ramp(int from, int to) => Ramps.GetOrAdd((from, to), colors =>
        Enumerable.Range(0, Bars * 6).Select(i =>
        {
            var p = .5 + .5 * Math.Sin(Tau * i / (Bars * 6));
            return Color(Encode(Blend(16)), Encode(Blend(8)), Encode(Blend(0)));

            double Blend(int shift) => Lerp(Decode(Channel(colors.From, shift)), Decode(Channel(colors.To, shift)), p);
            static double Decode(int value) => value <= 10 ? value / (255 * 12.92) : Math.Pow((value / 255.0 + .055) / 1.055, 2.4);
            static int Encode(double value) => Round(255 * (value <= .0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - .055));
        }).ToArray());

    private static int Mix(int a, int b, double p) => p <= 0 ? a : p >= 1 ? b :
        Color(Blend(a, b, p, 16), Blend(a, b, p, 8), Blend(a, b, p, 0));
    private static int Blend(int a, int b, double p, int shift) => Round(Lerp(Channel(a, shift), Channel(b, shift), p));
    private static int Channel(int rgb, int shift) => (rgb >> shift) & 255;
    private static int Color(int r, int g, int b) => (r << 16) | (g << 8) | b;
    private static int Round(double value) => (int)Math.Floor(value + .5);
}
