using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;
using HandySteno.Motion;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip : FrameworkElement
{
    private GardenData model = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double lastFrame, toggleAt = -10, revisedAt = -10, speakerAt;
    private double gardener, editAt = -10;
    // A ready recording getting voices: the gardener comes from home, plants, and goes back after the revise.
    private bool sowing;
    private double sowAt = -10, sowDoneAt = -10, sowReturnAt = -10;
    private GardenMark? editing;
    private bool ticking, started, ready, showSpeakers = true, stopped, noSpeech, subscribed;
    private bool busy => model.Busy;
    private bool failed => model.Failed;
    private GardenScene scene = new();
    private bool externalWork;
    private int demoSequence;
    private HeroFrame TractorFrame => scene.Heroes[1];
    private HeroFrame HomeFrame => scene.Heroes[0];
    private double Position => TractorFrame.PositionSeconds;
    private bool SceneMoving => scene.Heroes.Any(hero => hero.Progress < 1)
        || TractorFrame.State.StartsWith("работает.") && Position < scene.ReadySeconds;

    internal void ApplyWork(WorkUpdate update)
    {
        externalWork = true;
        scene.Advance(Now);
        scene.Apply(update);
        Wake();
    }

    private void DemoWork(string state, string? reason = null, int queue = 0,
        int? from = null, IReadOnlyList<double>? values = null, string job = "loudness")
    {
        if (externalWork) return;
        scene.Advance(Now);
        var work = new WorkJob("demo", job, state, reason, queue, model.At, model.Duration,
            ++demoSequence, [], [], []);
        scene.Apply(new WorkUpdate(work, from, values ?? [], [], []));
    }

    private void ResetScene()
    {
        scene = new GardenScene { Animate = RayMotion.Current.Allows(RayRole.Morph) };
        externalWork = false;
        demoSequence = 0;
    }
    private int selectedSign;
    private ContextMenu? signMenu;
    private double pieceEnd;
    private int[] speakers = [];
    private IReadOnlyList<GardenMark> marks = [];
    private WorkSpeakerPiece?[] barPieces = [];
    private int?[] barVoices = [];
    private double cachedSpan = -1;
    private double[] nearestChange = [];
    private bool layoutDirty = true;
    private HashSet<WorkSpeakerPiece> changedSet = [];
    private Dictionary<double, GardenMark> oldMarks = new();
    // The revise as a walk: the gardener goes to each changed sign, thinks, digs the old one out and plants the new.
    private sealed record Replant(GardenMark Mark, GardenMark? Old, double X, double Arrive, double ThinkEnd, double DigEnd, double PlantEnd);
    private List<Replant> replants = [];
    private double replantFrom, replantStartX, replantEnd = -10;
    private string status = "";

    private readonly List<(GardenMark Mark, Rect Bounds)> hits = [];
    private readonly Dictionary<double, double> planted = new();
    private const double Ground = 96, Ribbon = 75, Left = 13;
    private double Span => Math.Max(1, ActualWidth - Left * 2);
    private double Now => clock.Elapsed.TotalSeconds;
    private bool Animate => scene.Animate;
    private double X(double seconds) => Left + Span * (model.Duration > 0 ? Math.Clamp(seconds / model.Duration, 0, 1) : 0);
    public event Action<WorkSpeakerPiece, int?>? SpeakerPicked;
    internal bool IsMoving => ticking;

    public GardenStrip()
    {
        ResetScene();
        MinHeight = 132;
        ClipToBounds = true;
        Focusable = true;
        KeyboardNavigation.SetIsTabStop(this, true);
        GotKeyboardFocus += (_, _) => InvalidateVisual();
        LostKeyboardFocus += (_, _) => InvalidateVisual();
        Loaded += (_, _) =>
        {
            if (subscribed) return;
            subscribed = true;
            AttachZoom();
            IsVisibleChanged += ZoomVisibility;
            RayMotion.Current.Changed += MotionChanged;
            if (Application.Current is App app) app.ThemeChanged += InvalidateVisual;
            MotionChanged();
        };
        Unloaded += (_, _) =>
        {
            if (!subscribed) return;
            subscribed = false;
            IsVisibleChanged -= ZoomVisibility;
            DetachZoom();
            RayMotion.Current.Changed -= MotionChanged;
            if (Application.Current is App app) app.ThemeChanged -= InvalidateVisual;
            Tick(false);
        };
        MouseMove += (_, e) =>
        {
            var mark = Hit(e.GetPosition(this));
            ToolTip = mark == null ? null : Label(mark);
            Cursor = Cursors.Arrow;
        };
        MouseRightButtonUp += (_, e) =>
        {
            var point = e.GetPosition(this);
            if (Hit(point) is not { } mark) return;
            Focus();
            selectedSign = hits.FindIndex(h => h.Mark == mark);
            OpenMenu(point);
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && signMenu?.IsOpen == true) { signMenu.IsOpen = false; escapeZoom = Ctrl; ResetZoom(); e.Handled = true; return; }
            if (hits.Count == 0) return;
            if (e.Key is Key.Left or Key.Up or Key.Right or Key.Down)
            {
                selectedSign = Math.Clamp(selectedSign + (e.Key is Key.Left or Key.Up ? -1 : 1), 0, hits.Count - 1);
                InvalidateVisual();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter || e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                var bounds = hits[Math.Clamp(selectedSign, 0, hits.Count - 1)].Bounds;
                OpenMenu(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
                e.Handled = true;
            }
        };
    }

    public bool ShowSpeakers
    {
        get => showSpeakers;
        set
        {
            if (showSpeakers == value) return;
            showSpeakers = value;
            if (Home == null || !Animate || !ready || !Sweeping(Now))
            {
                sweepSpeakers = value;
                toggleAt = Home != null && !ready ? -10 : Now;
            }
            scene.Advance(Now);
            scene.ToggleSpeakers();
            Wake();
        }
    }

    public void AddLoudness(int from, IReadOnlyList<double> values)
    {
        model.AddLoudness(from, values);
        if (!started && model.Started) started = true;
        DemoWork("working", from: from, values: values);
        Wake();
    }

    public void SetPlow(double atS, double durationS)
    {
        started = true;
        if (busy) status = "";
        if (model.Duration != durationS) layoutDirty = true;
        model.SetPlow(atS, durationS);
        DemoWork("working");
        Wake();
    }

    public void AddSpeakers(IReadOnlyList<WorkSpeakerPiece> pieces)
    {
        ReadyVoice = null;
        if (ready && !failed && Animate && !sowing && pieces.Count > 0)
        {
            scene.Advance(Now);
            scene.FindSpeakers();
            sowing = true;
            sowAt = Now;
            sowDoneAt = sowReturnAt = -10;
            gardener = 0;
            planted.Clear();
        }
        model.AddSpeakers(pieces);
        DemoWork("working", job: "speakers");
        RefreshPieces();
        speakerAt = Now;
        Wake();
    }

    public void Revise(IReadOnlyList<WorkSpeakerPiece> final)
    {
        ReadyVoice = null;
        EnsureLayout();
        oldMarks = new();
        foreach (var mark in marks)
            foreach (var piece in mark.Pieces) oldMarks[piece.StartS] = mark;
        double fromX = sowing ? X(gardener) : Left - 25;
        if (sowing) { gardener = pieceEnd; foreach (var piece in model.Pieces) planted.TryAdd(piece.StartS, Now); }
        var before = marks.ToList();
        changedSet = new(model.Revise(final));
        DemoWork("done", job: "speakers");
        RefreshPieces();
        PlanReplants(fromX, before);
        if (sowing) sowDoneAt = Math.Max(Now, replantEnd) + .1;
        revisedAt = Now;
        Wake();
    }

    private void PlanReplants(double fromX, IReadOnlyList<GardenMark> before)
    {
        EnsureLayout();
        replants = [];
        replantFrom = Now + (sowing ? 0 : .2);
        replantStartX = fromX;
        replantEnd = -10;
        if (!Animate) return;
        // The core cuts the final pieces anew, so the old sign is the one at the same place, not the same piece.
        // Only signs that look different are replanted; the rest change quietly.
        var olds = new Dictionary<GardenMark, GardenMark?>();
        foreach (var mark in marks)
        {
            var old = before.Count == 0 ? null : before.MinBy(o => Math.Abs(o.X - mark.X));
            if (old != null && Math.Abs(old.X - mark.X) > 10) old = null;
            if (old != null && old.Sign == mark.Sign && old.Speakers.SequenceEqual(mark.Speakers)) continue;
            olds[mark] = old;
        }
        var left = olds.Keys.ToList();
        // Many changes: the gardener hurries so the walk takes about 12 s.
        double pace = Math.Clamp(12 / Math.Max(1, left.Count * 1.6), .25, 1);
        double t = replantFrom, x = fromX;
        while (left.Count > 0)
        {
            // Nearest first, so the walk does not zigzag.
            var next = left.MinBy(m => Math.Abs(Left + m.X - 7 - x))!;
            left.Remove(next);
            double to = Left + next.X - 7;
            double arrive = t + Math.Max(.25 * pace, Math.Abs(to - x) / (140 / pace));
            var step = new Replant(next, olds[next], to, arrive, arrive + .6 * pace, arrive + .9 * pace, arrive + 1.3 * pace);
            replants.Add(step);
            (t, x) = (step.PlantEnd, to);
        }
        if (replants.Count > 0) replantEnd = t;
    }

    private Replant? ReplantOf(GardenMark mark) => replants.FirstOrDefault(r => SamePlace(r.Mark, mark));

    public void Finish()
    {
        model.Finish();
        started = true;
        DemoWork("done", noSpeech ? "silence" : null);
        DemoWork("done", job: "speakers");
        Wake();
    }

    public void ShowReady(IReadOnlyList<double> loudness, IReadOnlyList<WorkSpeakerPiece> speakers)
    {
        ShowReady(loudness, speakers, model.Duration > 0 ? model.Duration : Math.Max(1, speakers.Select(p => p.EndS).DefaultIfEmpty(1).Max()));
    }

    public void ShowReady(IReadOnlyList<double> loudness, IReadOnlyList<WorkSpeakerPiece> speakers, double durationS)
    {
        ReadyVoice = null;
        model = GardenData.Ready(loudness, speakers, durationS);
        ResetScene();
        scene.OpenReady(durationS, loudness);
        planted.Clear();
        started = ready = true;
        sowing = false;
        sowAt = sowDoneAt = sowReturnAt = -10;
        stopped = noSpeech = false;
        editing = null;
        changedSet.Clear();
        oldMarks.Clear();
        RefreshPieces();
        status = "";
        gardener = durationS;
        toggleAt = revisedAt = editAt = -10;
        sweepSpeakers = showSpeakers;
        selectedSign = 0;
        Wake();
    }

    public void SetQueue(int place)
    {
        status = place switch { 0 => "", 1 => "В очереди первая", 2 => "В очереди вторая", 3 => "В очереди третья", 4 => "В очереди четвёртая", 5 => "В очереди пятая", _ => $"Место в очереди — {place}" };
        if (place == 0 && busy) model.Continue();
        if (place > 0) DemoWork("queued", queue: place);
        Wake();
    }

    public void ShowNoSpeech(string reason)
    {
        noSpeech = reason == "silence";
        if (demoSequence > 0 && !ready) DemoWork("done", reason, job: "text");
        status = reason switch
        {
            "silence" => "Звука нет",
            "sound" => "Звук есть, но речи не найдено",
            _ => "Речи не найдено"
        };
        Wake();
    }

    public void Stop(string state, string? reason)
    {
        status = model.Stop(state, reason);
        stopped = !busy;
        if (failed) layoutDirty = true;
        DemoWork(state, reason);
        Wake();
    }

    private void MotionChanged()
    {
        scene.Animate = RayMotion.Current.Allows(RayRole.Morph);
        if (!Animate)
        {
            if (!failed && !busy) gardener = Position;
            ready = model.Finished || failed;
            model.ClearResume();
            toggleAt = -10;
            sweepSpeakers = showSpeakers;
            UpdateHome();
            Tick(false);
            if (zoomAnimating) { StopZoomMotion(); RefreshZoom(); }
            InvalidateVisual();
        }
        else Wake();
    }

    private void Wake()
    {
        RefreshZoomPosition();
        PlayerChanged?.Invoke();
        UpdateHome();
        if (!Animate) { MotionChanged(); return; }
        InvalidateVisual();
        Tick(IsLoaded);
    }

    private void Tick(bool want)
    {
        if (want == ticking) return;
        ticking = want;
        if (want)
        {
            lastFrame = Now;
            CompositionTarget.Rendering += Frame;
        }
        else CompositionTarget.Rendering -= Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        double now = Now, dt = Math.Min(.05, now - lastFrame);
        lastFrame = now;
        scene.Advance(now);
        bool moving = SceneMoving;
        if (started && !ready && !busy && !stopped)
        {
            double target = Math.Min(Position, pieceEnd);
            gardener = Math.Min(target, gardener + model.Duration * dt * .4);
            moving |= gardener < target;
            foreach (var piece in model.Pieces)
                if (piece.StartS <= gardener)
                {
                    planted.TryAdd(piece.StartS, now);
                    moving |= now - planted[piece.StartS] < .19;
                }
            ready = model.Finished && TractorFrame.State == "итог" && HomeFrame.State == "итог";
            moving |= !model.Finished && now - speakerAt < 1.25;
        }
        if (sowing)
        {
            moving = true;
            if (now - sowAt >= HomeDeparture)
            {
                gardener = Math.Min(pieceEnd, gardener + model.Duration * dt * .4);
                foreach (var piece in model.Pieces)
                    if (piece.StartS <= gardener) planted.TryAdd(piece.StartS, now);
            }
            // Done after the revise, or when nothing came for a while.
            bool done = sowDoneAt > 0 ? now >= sowDoneAt : now - speakerAt > 4;
            if (done && gardener >= pieceEnd) { sowing = false; sowReturnAt = now; }
        }
        moving |= now - sowReturnAt < HomeReturn + .1;
        if (failed && !ready) ready = !SceneMoving;
        if (now - revisedAt >= 1.2 && now >= replantEnd) { oldMarks.Clear(); changedSet.Clear(); replants.Clear(); }
        if (now - editAt >= 1.2) editing = null;
        if (Home != null && ready && !failed && !Sweeping(now) && sweepSpeakers != showSpeakers)
        {
            UpdateHome();
            sweepSpeakers = showSpeakers;
            toggleAt = now;
        }
        moving |= Sweeping(now) || now - revisedAt < 1.2 || now < replantEnd + .35 || now - editAt < 1.2;
        UpdateHome();
        InvalidateVisual();
        RefreshZoomPosition();
        Tick(moving);
    }

    private GardenMark? Hit(Point point) => hits.LastOrDefault(h => h.Bounds.Contains(point)).Mark;
    private static string Label(GardenMark mark) => mark.Label;

    private int[] Speakers => speakers;

    private void RefreshPieces()
    {
        layoutDirty = true;
        pieceEnd = model.Pieces.Select(p => p.EndS).DefaultIfEmpty(0).Max();
        speakers = model.Pieces.SelectMany(p => p.Speakers ?? (p.Speaker is int s ? new[] { s } : [])).Distinct().Order().ToArray();
    }

    private void EnsureLayout()
    {
        if (!layoutDirty && cachedSpan == Span) return;
        layoutDirty = false;
        cachedSpan = Span;
        marks = GardenLayout.Place(failed ? model.Pieces.Where(p => p.StartS <= gardener).ToArray() : model.Pieces, model.Duration, Span, 19);
        int bars = Math.Max(1, (int)(Span / 2));
        barPieces = new WorkSpeakerPiece?[bars];
        nearestChange = new double[bars];
        barVoices = new int?[bars];
        for (int i = 0; i < bars; i++)
        {
            double time = (i + .5) / bars * model.Duration;
            barPieces[i] = model.Pieces.LastOrDefault(p => p.StartS <= time && p.EndS >= time);
            barVoices[i] = ReadyVoice?.Invoke(time);
            double fraction = (i + .5) / bars;
            nearestChange[i] = marks.Count == 0 ? -1 : marks.MinBy(m => Math.Abs(m.X / Span - fraction))!.X / Span;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new GardenPeer(this);

    private sealed class GardenPeer(GardenStrip owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() => "Грядка записи";
        protected override string GetHelpTextCore() => owner.status.Length > 0 ? owner.status : owner.ready ? "Готово" : "Фоновая работа над записью";
    }

    private void OpenMenu(Point point, GardenMark? chosen = null)
    {
        var mark = chosen ?? Hit(point);
        if (mark == null) return;
        var menu = ContextMenus.Create(this, position: point);
        signMenu = menu;
        menu.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { escapeZoom = Ctrl; ResetZoom(); } };
        menu.Closed += (_, _) => { signMenu = null; if (!Ctrl) ResetZoom(); Focus(); };
        foreach (var piece in mark.Pieces)
        {
            var target = mark.Pieces.Count == 1 ? null : new MenuItem { Header = TimeSpan.FromSeconds(piece.StartS).ToString(@"mm\:ss") };
            if (target != null) menu.Items.Add(target);
            foreach (int? speaker in Speakers.Select(s => (int?)s).Append(null))
            {
                var item = new MenuItem { Header = speaker is int s ? $"Собеседник {s}" : "Новый собеседник",
                    Icon = new RaySign { Width = 18, Height = 18, State = new() { Count = 12, Speakers = [new(speaker ?? (Speakers.DefaultIfEmpty(0).Max() + 1), 1)] } } };
                item.Click += (_, _) =>
                {
                    editing = mark;
                    editAt = Now;
                    SpeakerPicked?.Invoke(piece, speaker);
                    Wake();
                };
                if (target == null) menu.Items.Add(item); else target.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }
}
