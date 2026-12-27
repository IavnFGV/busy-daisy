using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;
using BusyGarden.Motion;
using HandySteno.Motion;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip : FrameworkElement
{
    private GardenData model = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private HeroFrame GardenerFrame => scene.Gardener;
    private HeroFrame RibbonFrame => scene.Ribbon;
    private double gardener => GardenerFrame.Position;
    private bool ticking, started, ready, showSpeakers = true, stopped, noSpeech, subscribed;
    private bool busy => model.Busy;
    private bool failed => model.Failed;
    private GardenScene scene = new();
    private bool externalWork;
    private int demoSequence;
    private HeroFrame TractorFrame => scene.Tractor;
    private HeroFrame HomeFrame => scene.Home;
    private double Position => TractorFrame.Position;
    private bool SceneMoving => scene.HeroesMoving
        || scene.GardenerMoving || TractorFrame.State.StartsWith("работает.") && Position < scene.ReadySeconds;

    internal void ApplyWork(WorkUpdate update)
    {
        externalWork = true;
        scene.Advance(Now);
        scene.Apply(update);
        Wake();
    }

    private void DemoWork(string state, string? reason = null, int queue = 0,
        int? from = null, IReadOnlyList<double>? values = null, string job = "loudness", IReadOnlyList<WorkSpeakerPiece>? pieces = null, IReadOnlyList<WorkSpeakerPiece>? revised = null)
    {
        if (externalWork) return;
        scene.Advance(Now);
        var work = new WorkJob("demo", job, state, reason, queue, model.At, model.Duration,
            ++demoSequence, [], [], []);
        scene.Apply(new WorkUpdate(work, from, values ?? [], [], pieces ?? [], revised));
    }

    private void ResetScene()
    {
        scene = new GardenScene
        {
            Animate = RayMotion.Current.Allows(RayRole.Morph),
            ChooseSigns = (pieces, duration) => GardenLayout.Place(pieces, duration, Span, SignWidth).Select(m => m.Start).ToHashSet(),
        };
        externalWork = false;
        demoSequence = 0;
    }
    private int selectedSign;
    private ContextMenu? signMenu;
    internal FeedView? SpeakerFeed { get; set; }
    private bool SignMenuOpen => signMenu?.IsOpen == true || SpeakerFeed?.MenuOpen == true;
    private int[] speakers = [];
    private IReadOnlyList<GardenMark> marks = [];
    private WorkSpeakerPiece?[] barPieces = [];
    private int?[] barVoices = [];
    private double cachedSpan = -1;
    private double[] nearestChange = [];
    private bool layoutDirty = true;
    private string fallbackStatus = "";
    private string status { get => scene.Message ?? fallbackStatus; set => fallbackStatus = value; }

    private readonly List<(GardenMark Mark, Rect Bounds)> hits = [];
    private const double Ground = 96, Ribbon = 68, Left = 13, SignWidth = 12;
    private static double SignY(int level) => Ribbon - level * 20;
    private double Span => Math.Max(1, ActualWidth - Left * 2);
    private double Now => clock.Elapsed.TotalSeconds;
    private bool Animate => scene.Animate;
    private double X(double seconds) => Left + Span * (model.Duration > 0 ? Math.Clamp(seconds / model.Duration, 0, 1) : 0);
    public event Action<WorkSpeakerPiece, int?>? SpeakerPicked;
    internal event Action<double>? SignChosen;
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
            if (Application.Current is App app) app.ThemeChanged += RefreshFrameTheme;
            MotionChanged();
        };
        SizeChanged += (_, _) => RefreshFrameCard();
        Unloaded += (_, _) =>
        {
            if (!subscribed) return;
            subscribed = false;
            IsVisibleChanged -= ZoomVisibility;
            DetachZoom();
            RayMotion.Current.Changed -= MotionChanged;
            if (Application.Current is App app) app.ThemeChanged -= RefreshFrameTheme;
            Tick(false);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && signMenu?.IsOpen == true) { signMenu.IsOpen = false; escapeZoom = Ctrl; ResetZoom(); e.Handled = true; return; }
            if (hits.Count == 0) return;
            if (e.Key is Key.Left or Key.Up or Key.Right or Key.Down)
            {
                selectedSign = Math.Clamp(selectedSign + (e.Key is Key.Left or Key.Up ? -1 : 1), 0, hits.Count - 1);
                SignChosen?.Invoke(hits[selectedSign].Mark.Start);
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
            scene.Advance(Now);
            scene.ToggleSpeakers(value);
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
        model.AddSpeakers(pieces);
        DemoWork("working", job: "speakers", pieces: pieces);
        RefreshPieces();
        Wake();
    }

    public void Revise(IReadOnlyList<WorkSpeakerPiece> final)
    {
        ReadyVoice = null;
        model.Revise(final);
        DemoWork("done", job: "speakers", revised: final);
        RefreshPieces();
        Wake();
    }

    internal void ReviseReady(IReadOnlyList<WorkSpeakerPiece> final)
    {
        int previousCount = model.Pieces.Count;
        if (model.Revise(final).Count == 0 && previousCount == model.Pieces.Count) return;
        ReadyVoice = null;
        scene.Advance(Now);
        scene.ReviseReadySpeakers(final);
        RefreshPieces();
        Wake();
    }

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
        scene.OpenReady(durationS, loudness, speakers);
        if (!showSpeakers) scene.ToggleSpeakers(false, fly: false);
        started = ready = true;
        stopped = noSpeech = false;
        RefreshPieces();
        status = "";
        selectedSign = 0;
        Wake();
    }

    public void SetQueue(int place)
    {

        if (place == 0 && busy) model.Continue();
        if (place > 0) DemoWork("queued", queue: place);
        Wake();
    }

    public void ShowNoSpeech(string reason)
    {
        noSpeech = reason == "silence";
        string? previous = scene.Message;
        scene.ShowNoSpeech(reason);
        if (previous != scene.Message) Wake();
    }

    public void Stop(string state, string? reason)
    {
        model.Stop(state, reason);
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
            ready = model.Finished || failed;
            model.ClearResume();
            UpdateHome();
            Tick(false);
            breeze.Calm();
            played.Calm();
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
            CompositionTarget.Rendering += Frame;
        }
        else CompositionTarget.Rendering -= Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        scene.Advance(Now);
        Rustle();
        breeze.Advance(Now);
        played.Advance(Now);
        bool moving = SceneMoving || breeze.Blowing(Now) || played.Blowing(Now);
        if (started && !ready && !busy && !stopped)
            ready = model.Finished && TractorFrame.State == "итог" && HomeFrame.State == "итог";
        if (failed && !ready) ready = !SceneMoving;
        UpdateHome();
        if (tiled && Still && tileStrip?.Trip == scene.Trip) Sway();
        else InvalidateVisual();
        RefreshZoomPosition();
        Tick(moving);
    }

    private GardenMark? Hit(Point point) => hits.LastOrDefault(h => h.Bounds.Contains(point)).Mark;
    /// <summary>The name the person has in the conversation, when it is open.</summary>
    private string Label(GardenMark mark) =>
        mark.Speaker != null && SpeakerFeed?.RowsFor(mark) is [var row, ..] ? row.Part.Label : mark.Label;

    private int[] Speakers => speakers;

    private void RefreshPieces()
    {
        layoutDirty = true;
        speakers = model.Pieces.SelectMany(p => p.Speakers ?? (p.Speaker is int s ? new[] { s } : [])).Distinct().Order().ToArray();
    }

    private void EnsureLayout()
    {
        if (!layoutDirty && cachedSpan == Span) return;
        layoutDirty = false;
        if (cachedSpan != Span) { cachedSpan = Span; scene.SignsMoved(); }
        marks = GardenLayout.Place(model.Pieces, model.Duration, Span, SignWidth);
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
        protected override string GetNameCore() => Speech.Text("garden.the-garden-bed");
        protected override string GetHelpTextCore() => owner.status.Length > 0 ? owner.status : owner.ready ? Speech.Text("common.done") : Speech.Text("garden.background-work-on-the-recording");
    }

    private void OpenMenu(Point point, GardenMark? chosen = null)
    {
        HideFrameCard();
        var mark = chosen ?? Hit(point);
        if (mark == null) return;
        if (SpeakerFeed is { } feed)
        {
            var rows = feed.RowsFor(mark);
            if (PlayerPlan.HasSingleSpeaker(rows)) OpenRows(rows);
            else if (rows.Count > 1)
            {
                var times = ContextMenus.Create(this, position: point);
                signMenu = times;
                times.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { escapeZoom = Ctrl; ResetZoom(); } };
                times.Closed += (_, _) =>
                {
                    signMenu = null;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (SignMenuOpen) return;
                        if (!Ctrl) ResetZoom();
                        Focus();
                    }, System.Windows.Threading.DispatcherPriority.Background);
                };
                foreach (var row in rows)
                {
                    var item = new MenuItem { Header = $"{CallTime.Format(row.Start)} — {row.Part.Label}" };
                    item.Click += (_, _) => Dispatcher.BeginInvoke(() => OpenRows([row]));
                    times.Items.Add(item);
                }
                times.IsOpen = true;
            }
            return;

            void OpenRows(IReadOnlyList<FeedRow> selected) => feed.OpenSpeakerMenu(selected, this, point, closed: () =>
            {
                if (!Ctrl) ResetZoom();
                Focus();
            });
        }
        if (SpeakerPicked == null) return;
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
                var item = new MenuItem { Header = speaker is int s ? Speech.Text("garden.speaker", s) : Speech.Text("common.new-speaker"),
                    Icon = new RaySign { Width = 18, Height = 18, State = new() { Count = 12, Speakers = [new(speaker ?? (Speakers.DefaultIfEmpty(0).Max() + 1), 1)] } } };
                item.Click += (_, _) =>
                {
                    scene.Advance(Now);
                    scene.EditSpeaker(piece.StartS, speaker ?? (Speakers.DefaultIfEmpty(0).Max() + 1));
                    SpeakerPicked?.Invoke(piece, speaker);
                    Wake();
                };
                if (target == null) menu.Items.Add(item); else target.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }
}
