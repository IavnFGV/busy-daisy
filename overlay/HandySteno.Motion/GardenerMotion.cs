using HandySteno.Client;

namespace HandySteno.Motion;

/// <param name="Fresh">Nothing stood here before: there is nothing to show until it grows.</param>
/// <param name="Gone">The sign is taken away and nothing is planted instead.</param>
public sealed record SignFrame(WorkSpeakerPiece Piece, WorkSpeakerPiece? Previous, HeroFrame Motion, bool Fresh = false, bool Gone = false);

/// <param name="choose">Starts of the pieces that get a sign, out of all pieces of the given duration. Null: every piece.</param>
internal sealed class GardenerMotion(Func<IReadOnlyList<WorkSpeakerPiece>, double, IReadOnlySet<double>?> choose)
{
    private readonly HeroMotion gardener = new(GardenModel.GD, "дома");
    private readonly HeroMotion ribbon = new(GardenModel.ZN, "итог");
    private sealed record Sign(WorkSpeakerPiece Piece, HeroMotion Motion)
    {
        public WorkSpeakerPiece? Previous { get; set; }
        public bool Fresh { get; set; }
        public bool Gone { get; set; }
        public bool Passed { get; set; } // Walked by without planting.
        public void Done() { Previous = null; Fresh = Gone = false; }
    }
    private readonly SortedDictionary<double, Sign> signs = new();
    private readonly Queue<double> replant = new();
    private bool ready, finished, busy, failed, skipped, requested, again, visible = true;
    private double now, limit, duration;
    private double returnFrom;
    private double? activeReplant;
    private IReadOnlySet<double>? stops;
    public HeroFrame Frame => gardener.Frame(now);
    public HeroFrame Sweep => ribbon.Frame(now);
    public HeroFrame Ribbon => ribbon.Frame(now) with { Signs = Signs };
    public bool HeroesMoving => gardener.Progress(now) < 1 || ribbon.Progress(now) < 1;
    public IReadOnlyList<SignFrame> Signs => signs.Values.Select(s => new SignFrame(s.Piece, s.Previous, s.Motion.Frame(now), s.Fresh, s.Gone)).ToArray();
    public bool Moving => gardener.State.StartsWith("работает.") && gardener.State != "работает.думает" || !gardener.Complete(now) || !ribbon.Complete(now) || signs.Values.Any(s => !s.Motion.Complete(now));
    public double NextEnd => signs.Values.Select(s => s.Motion.LastEnd).Append(gardener.LastEnd).Append(ribbon.LastEnd).Where(t => t > now).DefaultIfEmpty(double.PositiveInfinity).Min();

    public void OpenReady(IEnumerable<WorkSpeakerPiece> pieces, double length)
    {
        ready = true;
        duration = length;
        limit = length;
        foreach (var piece in pieces) Add(piece);
        Choose();
        Settle();
    }

    private void Add(WorkSpeakerPiece piece)
    {
        if (signs.ContainsKey(piece.StartS)) return;
        var motion = new HeroMotion(GardenModel.ZN, "нет") { Position = piece.StartS };
        signs.Add(piece.StartS, new Sign(piece, motion));
    }

    private bool IsStop(double start) => stops?.Contains(start) ?? true;

    /// <summary>Call when the pieces, the duration or the width of the scale have changed.</summary>
    public void Choose()
    {
        stops = choose(signs.Values.Select(s => s.Piece).ToArray(), duration);
        foreach (var sign in signs.Values.Where(s => s.Passed && IsStop(s.Piece.StartS)))
        {
            // The speaker went on talking after the gardener had passed: the daisy comes up by itself.
            sign.Passed = false;
            if (!gardener.State.StartsWith("работает.")) continue;
            sign.Motion.Reconcile("нет", now);
            sign.Motion.Take(1, now);
        }
    }

    public void Find()
    {
        if (!ready || requested) return;
        requested = true;
        finished = failed = busy = skipped = again = false;
        gardener.Position = 0;
        gardener.Reconcile("дома", now);
    }

    public void Apply(WorkUpdate update, bool animate)
    {
        var work = update.Work;
        if (ready && work.State == "working" && !requested) Find();
        // Asked once more while he is on his way home: he gets there first and goes out again.
        else if (ready && work.State == "working" && gardener.State is "возвращается" or "улетает" or "раскрывается") again = true;
        bool wasBusy = busy;
        busy = work.State == "skipped" && work.Reason == "busy";
        failed = work.State == "failed";
        skipped = work.State == "skipped" && !busy;
        finished = work.State == "done" || skipped;
        foreach (var piece in update.AddedSpeakers) Add(piece);
        if (update.AddedSpeakers.Count > 0) Choose();
        if (update.RevisedSpeakers is { } revised) Revise(revised);
        if (animate && gardener.State == "итог") StartReadyEdit();
        if (!animate) { Settle(); return; }
        if (ready && requested && gardener.State == "дома" && work.State == "working") gardener.Take(2, now);
        if (busy) Enter("ждёт", 11);
        if (failed)
        {
            Enter("итог", 17);
            foreach (var sign in signs.Values.Where(s => s.Motion.State == "нет")) sign.Motion.Take(10, now);
        }
        if (wasBusy && work.State == "working" && gardener.State == "ждёт") gardener.Take(12, now);
    }

    private static bool SameLook(WorkSpeakerPiece a, WorkSpeakerPiece b) => a.SureVoice == b.SureVoice;

    private void Revise(IReadOnlyList<WorkSpeakerPiece> pieces)
    {
        var before = signs.Values.ToArray();
        var stood = stops;
        bool Stood(double start) => stood?.Contains(start) ?? true;
        signs.Clear();
        replant.Clear();
        activeReplant = null;
        foreach (var piece in pieces) Add(piece);
        Choose();
        foreach (var piece in pieces)
        {
            var sign = signs[piece.StartS];
            var old = before.FirstOrDefault(s => s.Piece.StartS == piece.StartS)
                ?? before.LastOrDefault(s => s.Piece.StartS < piece.StartS && s.Piece.EndS > piece.StartS);
            if (old == null || old.Motion.State == "нет") continue;
            sign.Motion.Reconcile("стоит.на_ленте", now);
            bool here = IsStop(piece.StartS), was = Stood(old.Piece.StartS) && (stood == null || old.Piece.StartS == piece.StartS);
            if (here == was && (!here || SameLook(old.Piece, piece))) { sign.Motion.Take(7, now); continue; }
            (sign.Previous, sign.Fresh, sign.Gone) = (was ? old.Piece : null, !was, !here);
            replant.Enqueue(piece.StartS);
        }
    }

    public void ReviseReady(IReadOnlyList<WorkSpeakerPiece> pieces, bool animate)
    {
        Revise(pieces);
        if (!animate) Settle();
        else if (gardener.State == "итог") StartReadyEdit();
    }

    private void StartReadyEdit()
    {
        if (!replant.TryDequeue(out double position)) return;
        gardener.Position = Math.Min(position, limit);
        gardener.Take(19, now);
        signs[position].Motion.Take(5, now);
    }

    public bool Visible => visible;
    public bool SweepDone(double time) => ribbon.Complete(time);

    public void Toggle(bool show, bool animate)
    {
        visible = show;
        ribbon.Reconcile(show ? "скрыт" : "итог", now);
        if (animate) ribbon.Take(show ? 9 : 8, now);
        else ribbon.Reconcile(show ? "итог" : "скрыт", now);
    }

    public void Edit(double position, int speaker, bool animate)
    {
        gardener.Reconcile("итог", now);
        gardener.Position = Math.Min(position, limit);
        if (animate) gardener.Take(19, now);
        if (signs.TryGetValue(position, out var sign))
        {
            var replacement = sign.Piece with { Speaker = speaker, Speakers = null, Sign = WorkSigns.Manual };
            signs[position] = new Sign(replacement, sign.Motion) { Previous = animate ? sign.Piece : null };
            sign.Motion.Reconcile(animate ? "стоит.на_ленте" : "итог", now);
            if (animate) sign.Motion.Take(5, now);
        }
    }

    public void ResumeActive()
    {
        if (!finished && !failed) gardener.Reconcile(busy ? "ждёт" : "работает.идёт", now);
    }

    public void Settle()
    {
        gardener.Reconcile("итог", now);
        gardener.Position = Math.Min(limit, signs.Values.Select(s => s.Piece.EndS).DefaultIfEmpty(0).Max());
        ribbon.Reconcile(visible ? "итог" : "скрыт", now);
        foreach (var sign in signs.Values)
        {
            sign.Motion.Reconcile(failed && sign.Motion.State is "нет" or "итог.серый" ? "итог.серый" : "итог", now);
            sign.Done();
        }
        replant.Clear(); activeReplant = null;
    }

    private void Enter(string state, int transition)
    {
        if (gardener.State == "работает.идёт") gardener.Take(transition, now);
        else gardener.Reconcile(state, now);
    }

    public void Advance(double time, double tractor, double length, bool split, bool animate)
    {
        double dt = time - now;
        now = time; limit = tractor;
        if (duration != length) { duration = length; Choose(); }
        gardener.Position = Math.Min(gardener.Position, limit);
        if (!animate) { Settle(); return; }
        foreach (var sign in signs.Values)
        {
            var m = sign.Motion;
            if (!m.Complete(now)) continue;
            if (m.State == "растёт")
            {
                if (m.TransitionId == "ZN-6") { m.Reconcile("итог", now); sign.Done(); }
                else m.Take(2, now);
            }
            else if (m.State == "уходит" && sign.Gone) { m.Reconcile("итог", now); sign.Done(); }
            else if (m.State == "уходит") m.Take(6, now);
            else if (m.State == "растёт.до_ленты") m.Take(4, now);
        }
        if (busy || failed) return;
        if (gardener.State.StartsWith("работает."))
            foreach (var sign in signs.Values.Where(s => s.Motion.State == "нет" && s.Piece.StartS <= gardener.Position && !IsStop(s.Piece.StartS)))
            {
                sign.Motion.Reconcile("итог", now);
                sign.Passed = true;
            }
        if (!ready && split && gardener.State == "дома") gardener.Take(1, now);
        if (gardener.TransitionId == "GD-18")
        {
            gardener.Position = Math.Min(limit, returnFrom * (1 - gardener.Progress(now)));
            foreach (var sign in signs.Values.Where(s => s.Motion.State == "стоит.у_борозды" && s.Piece.StartS >= gardener.Position))
                sign.Motion.Take(3, now);
        }
        // Walking continues while the last planting emotion is held.
        if (gardener.State != "работает.идёт" && !gardener.Complete(now)) return;
        switch (gardener.State)
        {
            case "превращается": gardener.Take(3, now); return;
            case "складывается": gardener.Take(22, now); return;
            case "летит": gardener.Take(4, now); return;
            case "работает.сажает": gardener.Take(6, now); return;
            case "работает.меняет": gardener.Take(20, now); StartReadyEdit(); return;
            case "возвращается" when ready: gardener.Take(23, now); return;
            case "возвращается":
                gardener.Take(18, now); requested = false; return;
            case "улетает": gardener.Take(24, now); return;
            case "раскрывается":
                gardener.Take(25, now);
                requested = false;
                if (again) { Find(); gardener.Take(2, now); }
                return;
            case "дома" when finished: gardener.Reconcile("итог", now); return;
        }
        if (gardener.State is "дома" or "итог") return;
        double end = signs.Values.Select(s => s.Piece.EndS).DefaultIfEmpty(0).Max();
        double target = Math.Min(limit, end);
        if (gardener.State == "ждёт" && (target > gardener.Position || finished && target >= end)) gardener.Take(10, now);
        if (gardener.State == "работает.думает" && (target > gardener.Position || finished)) gardener.Take(8, now);
        if (gardener.State == "работает.пересаживает")
        {
            if (activeReplant is double active && signs[active].Motion.State != "итог") return;
            activeReplant = null;
            if (replant.Count == 0) { Return(15); return; }
            double next = replant.Peek();
            if (next > limit) return;
            double distance = next - gardener.Position;
            gardener.Position += Math.Sign(distance) * Math.Min(Math.Abs(distance), duration * .4 * dt);
            if (Math.Abs(gardener.Position - next) > 1e-9) return;
            activeReplant = replant.Dequeue();
            signs[next].Motion.Take(5, now);
            return;
        }
        if (gardener.State != "работает.идёт") return;
        var unplanted = signs.Values.FirstOrDefault(s => s.Motion.State == "нет" && s.Piece.StartS <= target && IsStop(s.Piece.StartS));
        if (skipped)
        {
            if (replant.Count > 0) gardener.Take(13, now);
            else Return(16);
            return;
        }
        double stop = unplanted == null ? target : Math.Min(target, unplanted.Piece.StartS);
        gardener.Position = Math.Min(stop, gardener.Position + duration * .4 * dt);
        if (unplanted != null && gardener.Position >= unplanted.Piece.StartS)
        {
            gardener.Take(5, now); unplanted.Motion.Take(1, now); return;
        }
        if (gardener.Position < target) return;
        if (finished && target >= end)
        {
            if (replant.Count > 0) gardener.Take(13, now);
            else Return(14);
        }
        else if (limit < end) gardener.Take(9, now);
        else gardener.Take(7, now);
    }

    private void Return(int transition)
    {
        returnFrom = gardener.Position;
        gardener.Take(transition, now);

    }
}
