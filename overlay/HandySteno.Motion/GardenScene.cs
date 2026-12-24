using HandySteno.Client;

namespace HandySteno.Motion;

/// <summary>One recording's scene. Advance uses a caller-owned, monotonic time in seconds.</summary>
public sealed class GardenScene
{
    private readonly ButtonHomeMotion home = new();
    private GardenerMotion gardener;
    private readonly HeroMotion tractor = new(GardenModel.TR, "нет");
    private readonly double?[] peaks = new double?[WorkJob.LoudnessLength];
    private readonly Dictionary<string, string> jobs = new();
    private string? call;
    private double now, duration, at, silence, lastLook = double.NegativeInfinity, lastSmoke = double.NegativeInfinity;
    private int received, sequence, queue;
    private string? speechReason;
    private bool trip;
    private bool? wanted;
    private bool animate = true, done, noSpeech, busy, failed, readyDeparture, speakerRequest;
    private const double QuietPeak = .03;
    private const double NormalSpeed = .25;

    public GardenScene() => gardener = NewGardener();
    private GardenerMotion NewGardener() => new((pieces, length) => ChooseSigns?.Invoke(pieces, length));

    /// <summary>Starts of the pieces that get a sign. Without it every piece gets one.</summary>
    public Func<IReadOnlyList<WorkSpeakerPiece>, double, IReadOnlySet<double>>? ChooseSigns { get; init; }
    public void SignsMoved() => gardener.Choose();

    public IReadOnlyList<HeroFrame> Heroes => new[] { Home, Tractor, Gardener, Ribbon };
    // Every call builds a new frame, and the ribbon one for each sign too: take it once for a picture.
    public HeroFrame Home => home.Frame(now);
    public HeroFrame Tractor => tractor.Frame(now);
    public HeroFrame Gardener => gardener.Frame;
    public HeroFrame Ribbon => gardener.Ribbon;
    /// <summary>The ribbon without its signs: cheap enough for every frame.</summary>
    public HeroFrame Sweep => gardener.Sweep;
    public bool HeroesMoving => home.Progress(now) < 1 || tractor.Progress(now) < 1 || gardener.HeroesMoving;
    public IReadOnlyList<SignFrame> Signs => gardener.Signs;
    public bool GardenerMoving => gardener.Moving;
    public double ReadySeconds => Math.Min(at, duration * received / peaks.Length);
    // A key, not a phrase: the scene lives longer than the language.
    private (string Key, int? Place)? message;
    public string? Message => Told(message);
    public static string QueueMessage(int place) => Told(QueueWords(place))!;
    public static string? SpeechMessage(string? reason) => Told(SpeechWords(reason));
    private static string? Told((string Key, int? Place)? words) =>
        words is not { } told ? null : told.Place is { } place ? Speech.Text(told.Key, place) : Speech.Text(told.Key);
    public bool Animate
    {
        get => animate;
        set
        {
            if (animate == value) return;
            animate = value;
            if (animate && jobs.GetValueOrDefault("speakers") is "working" or "skipped") gardener.ResumeActive();
            if (!animate) Settle();
            else if (!done && !failed)
            {
                // Restore the live state from the last data after motion is enabled.
                if (jobs.GetValueOrDefault("loudness") == "working")
                {
                    home.Reconcile("работает", now);
                    tractor.Reconcile("работает.пашет", now);
                }
                else if (queue > 0)
                {
                    home.Reconcile("дома.ждёт", now);
                    tractor.Reconcile(busy ? "ждёт.звонка" : "в очереди", now);
                }
                else if (busy)
                {
                    home.Reconcile("дома.ждёт", now);
                    tractor.Reconcile("ждёт.звонка", now);
                }
                else
                {
                    home.Reconcile("дома", now);
                    tractor.Reconcile("нет", now);
                }
            }
        }
    }

    public void Apply(WorkUpdate update)
    {
        var work = update.Work;
        if (call != null && call != work.Call) return;
        call = work.Call;
        if (work.Job is not ("loudness" or "text" or "speakers")) return;
        jobs[work.Job] = work.State;
        if (work.Job != "loudness")
        {
            if (work.Reason is "silence" or "sound" or "unknown") ShowNoSpeech(work.Reason);
            if (work.Job == "speakers")
            {
                speakerRequest = false;
                gardener.Apply(update, animate);
                if (work.State == "failed") message = ("scene.could-not-tell-the-voices", null);
                else if (work.State == "skipped" && work.Reason == "busy") message = ("scene.waiting-a-call-is-going", null);
                else if (work.State == "working" && speechReason == null) message = null;
            }
            if (animate) Resolve();
            return;
        }

        if (work.Seq == 1 && (sequence > 1 || done) && !busy && tractor.State == "итог")
        {
            home.Reconcile("дома", now);
            tractor.Reconcile("нет", now);
            tractor.Position = 0;
            Array.Clear(peaks);
            received = 0;
            at = 0;
            done = failed = noSpeech = false;
            speechReason = null;
            silence = 0;
            lastLook = lastSmoke = double.NegativeInfinity;
            trip = false;
            wanted = null;
            jobs.Remove("text");
            jobs.Remove("speakers");
            gardener = NewGardener();
        }
        sequence = work.Seq;
        if (work.DurationS is double length) duration = Math.Max(0, length);
        if (work.AtS is double progress) at = Math.Clamp(Math.Max(at, progress), 0, duration);
        if (update.AddedLoudnessFrom is int from)
        {
            for (int i = 0; i < update.AddedLoudness.Count; i++)
                if (from + i >= 0 && from + i < peaks.Length)
                    peaks[from + i] = update.AddedLoudness[i];
            while (received < peaks.Length && peaks[received].HasValue) received++;
        }
        queue = work.State == "queued" ? work.Queue : 0;
        bool silenceEnd = work.State == "skipped" && work.Reason == "silence";
        done = work.State == "done" || silenceEnd;
        if (work.Reason is "silence" or "sound" or "unknown") ShowNoSpeech(work.Reason);
        if (done) at = duration;
        tractor.Position = Math.Min(tractor.Position, ReadySeconds);
        UpdateMessage(work);
        if (!animate)
        {
            busy = work.State == "skipped" && work.Reason == "busy" || queue > 0 && busy;
            failed = work.State == "failed" || (work.State == "skipped" && !busy && !silenceEnd);
            Settle();
            return;
        }

        switch (work.State)
        {
            case "queued" when queue > 0:
                if (tractor.State == "нет") tractor.Take(1, now);
                else if (tractor.State == "в очереди") tractor.Take(2, now);
                if (home.State == "дома") home.Take(1, now);
                break;
            case "working":
                failed = false;
                if (busy)
                {
                    busy = false;
                    if (tractor.State == "ждёт.звонка") tractor.Take(12, now);
                    home.Depart(now);
                }
                else home.Depart(now);
                if (tractor.State == "ждёт.данных" && ReadySeconds > tractor.Position) tractor.Take(6, now);
                break;
            case "done":
            case "skipped" when silenceEnd:
                busy = failed = false;
                if (tractor.State == "ждёт.данных") tractor.Reconcile("работает.пашет", now);
                if (home.State is "дома" or "дома.ждёт" or "итог") Settle();
                break;
            case "failed":
                failed = true;
                busy = false;
                if (Working) tractor.Take(16, now);
                else tractor.Reconcile("итог", now, "failed_fade");
                home.Interrupted(now);
                break;
            case "skipped" when work.Reason == "busy":
                busy = true;
                message = ("scene.waiting-a-call-is-going", null);
                if (Working) tractor.Take(11, now);
                else tractor.Reconcile("ждёт.звонка", now, "lift");
                if (home.State == "работает") home.Return(12, now);
                else home.Reconcile("дома.ждёт", now);
                break;
            case "skipped" when work.Reason is "offline" or "missing":
                failed = true;
                busy = false;
                if (tractor.State == "нет") tractor.Take(work.Reason == "offline" ? 17 : 18, now);
                else if (tractor.State == "в очереди") tractor.Take(19, now);
                else tractor.Reconcile("итог", now);
                home.Reconcile("итог", now);
                break;
        }
        Resolve();
    }

    public void OpenReady(double durationSeconds, IReadOnlyList<double> loudness, IReadOnlyList<WorkSpeakerPiece>? speakers = null)
    {
        if (call != null || jobs.Count != 0) throw new InvalidOperationException("Use a new scene for a ready recording.");
        duration = at = Math.Max(0, durationSeconds);
        received = Math.Min(peaks.Length, loudness.Count);
        for (int i = 0; i < received; i++) peaks[i] = loudness[i];
        done = true;
        if (tractor.State == "нет") tractor.Take(20, now);
        gardener.OpenReady(speakers ?? [], duration);
        Settle();
    }

    /// <summary>The heroes are out for the check box: the tractor mows the signs or the gardener plants them.</summary>
    public bool Trip => trip;

    /// <param name="fly">False: the recording opens like that, nobody needs to drive out.</param>
    public void ToggleSpeakers(bool show = false, bool fly = true)
    {
        if (!animate || !fly) { gardener.Toggle(show, false); return; }
        // Before the end of the work, or while the heroes are out for something else, the signs just fade.
        if (!done || !trip && home.State != "итог") { gardener.Toggle(show, true); return; }
        // Another click on the way: this drive ends first, so nothing jumps.
        wanted = show;
        if (trip) return;
        trip = true;
        home.Take(15, now);
    }

    private void ResolveTrip()
    {
        bool change = wanted is bool show && show != gardener.Visible;
        if (home.State == "работает" && gardener.SweepDone(now))
        {
            if (change) { gardener.Toggle(wanted!.Value, true); return; }
            wanted = null;
            home.Return(17, now);
        }
        else if (home.State == "итог")
        {
            trip = change;
            if (change) home.Take(15, now);
        }
    }

    public void FindSpeakers() { gardener.Find(); UserDeparture(16); }
    public void ReviseReadySpeakers(IReadOnlyList<WorkSpeakerPiece> pieces) => gardener.ReviseReady(pieces, animate);
    public void EditSpeaker(double position, int speaker) => gardener.Edit(position, speaker, animate);

    private void UserDeparture(int transition)
    {
        if (!animate || home.State != "итог" || !done) return;
        readyDeparture = true;
        speakerRequest = transition == 16;
        home.Take(transition, now);
    }

    private bool Working => tractor.State.StartsWith("работает.", StringComparison.Ordinal);
    private bool DownstreamFinished => jobs.Where(j => j.Key is "text" or "speakers")
        .All(j => j.Value is "done" or "failed" or "skipped");

    private void Settle()
    {
        if (Working) tractor.Take(21, now);
        tractor.Reconcile("итог", now);
        home.Reconcile("итог", now);
        readyDeparture = speakerRequest = trip = false;
        if (wanted is bool show) gardener.Toggle(show, false);
        wanted = null;
        tractor.Position = ReadySeconds;
        home.Position = 0;
        gardener.Advance(now, tractor.Position, duration, false);
    }

    private void UpdateMessage(WorkJob work)
    {
        message = work.State switch
        {
            "queued" when queue > 0 => QueueWords(queue),
            "failed" => ("scene.could-not-measure-the-loudness", null),
            "skipped" when work.Reason == "busy" => ("scene.waiting-a-call-is-going", null),
            "skipped" when work.Reason == "offline" => ("scene.the-file", null),
            "skipped" when work.Reason == "missing" => ("scene.the-original-file-is-gone", null),
            _ => SpeechWords(speechReason)
        };
    }

    private static (string Key, int? Place) QueueWords(int place) => place switch
    {
        1 => ("scene.first-in-the-queue", null), 2 => ("scene.second-in-the-queue", null), 3 => ("scene.third-in-the-queue", null),
        4 => ("scene.fourth-in-the-queue", null), 5 => ("scene.fifth-in-the-queue", null), _ => ("scene.place-in-the-queue", place)
    };

    private static (string Key, int? Place)? SpeechWords(string? reason) => reason switch
    {
        "silence" => ("scene.quiet-nothing-can-be-heard", null),
        "sound" => ("scene.there-is-sound-but-no", null),
        "unknown" => ("scene.no-words-can-be-made", null),
        _ => null
    };

    public void ShowNoSpeech(string reason)
    {
        if (SpeechWords(reason) is not { } words) return;
        speechReason = reason;
        noSpeech = reason == "silence";
        message = words;
    }

    public void Advance(double nowSeconds)
    {
        if (!double.IsFinite(nowSeconds) || nowSeconds < now) throw new ArgumentOutOfRangeException(nameof(nowSeconds));
        if (!animate) { now = nowSeconds; gardener.Advance(now, tractor.Position, duration, false); return; }
        Resolve();
        while (now < nowSeconds)
        {
            double next = Math.Min(nowSeconds, gardener.NextEnd);
            if (gardener.Moving) next = Math.Min(next, now + .05);
            if (home.LastEnd > now) next = Math.Min(next, home.LastEnd);
            if (tractor.LastEnd > now) next = Math.Min(next, tractor.LastEnd);
            if (tractor.State is "работает.смотрит" or "работает.курит")
            {
                double minimum = tractor.Entered + MotionTimings.Seconds(tractor.State == "работает.смотрит" ? "look_min" : "smoke_min");
                if (minimum > now) next = Math.Min(next, minimum);
            }
            bool move = Working && home.State == "работает" && tractor.Complete(now) && !busy && !failed && tractor.Position < ReadySeconds;
            double speed = duration * NormalSpeed;
            if (ReadySeconds - tractor.Position > speed) speed *= MotionTimings.Seconds("tr_catchup");
            if (move && speed > 0)
            {
                double bin = duration / peaks.Length;
                int index = Math.Min(received - 1, (int)Math.Floor(tractor.Position / bin + 1e-9));
                double boundary = Math.Min(ReadySeconds, (index + 1) * bin);
                double distance = boundary - tractor.Position;
                if (distance > 0) next = Math.Min(next, now + distance / speed);
                double travelled = Math.Min(ReadySeconds - tractor.Position, speed * (next - now));
                if (distance > 0 && next >= now + distance / speed) travelled = distance;
                tractor.Position += travelled;
                if (index >= 0 && peaks[index] < QuietPeak) silence += travelled;
                else silence = 0;
            }
            now = next > now ? next : Math.Min(nowSeconds, Math.BitIncrement(now));
            Resolve();
            gardener.Advance(now, tractor.Position, duration, animate);
        }
    }

    private void Resolve()
    {
        if (home.Advance(now, tractor.Position))
        {
            if (tractor.State == "нет") tractor.Take(3, now);
            else if (tractor.State == "в очереди") tractor.Take(4, now);
        }
        if (trip) ResolveTrip();
        if (readyDeparture && !speakerRequest && DownstreamFinished && home.State == "работает")
        {
            readyDeparture = false;
            home.Return(7, now);
        }
        if (tractor.State == "в конце" && tractor.Complete(now) && DownstreamFinished)
        {
            tractor.Take(15, now);
            if (home.State == "работает")
            {
                if (noSpeech) home.Return(11, now);
                else home.Return(7, now);
            }
        }
        if (!Working || !tractor.Complete(now) || busy || failed || home.State != "работает") return;
        if (done && tractor.Position >= ReadySeconds && (received == peaks.Length || noSpeech))
        {
            if (noSpeech) tractor.Take(14, now);
            else if (tractor.State == "работает.пашет") tractor.Take(13, now);
            else { tractor.Reconcile("работает.пашет", now); tractor.Take(13, now); }
            return;
        }
        double age = now - tractor.Entered;
        switch (tractor.State)
        {
            case "работает.пашет" when silence >= MotionTimings.Seconds("silence_look") && now - lastLook >= MotionTimings.Seconds("look_cooldown"):
                tractor.Take(7, now); lastLook = now; break;
            case "работает.смотрит" when silence >= MotionTimings.Seconds("silence_smoke") && now - lastSmoke >= MotionTimings.Seconds("smoke_cooldown"):
                tractor.Take(9, now); lastSmoke = now; break;
            case "работает.смотрит" when silence == 0 && age >= MotionTimings.Seconds("look_min"):
                tractor.Take(8, now); break;
            case "работает.курит" when silence == 0 && age >= MotionTimings.Seconds("smoke_min"):
                tractor.Take(10, now); break;
            case "работает.пашет" when !done && tractor.Position >= ReadySeconds:
                tractor.Take(5, now); break;
        }
    }
}
