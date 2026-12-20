using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HandySteno.Client;

namespace HandySteno.Overlay;

public sealed partial class GardenStrip : FrameworkElement
{
    private GardenModel model = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double lastFrame, opened, finishAt = -1, toggleAt = -10, revisedAt = -10, speakerAt;
    private double gardener, editAt = -10;
    private GardenMark? editing;
    private bool ticking, started, ready, showSpeakers = true, busy, stopped, noSpeech, resume;
    private string status = "";
    private IReadOnlyList<WorkSpeakerPiece> changed = [];
    private readonly List<(GardenMark Mark, Rect Bounds)> hits = [];
    private readonly Dictionary<double, double> planted = new();
    private const double Ground = 96, Ribbon = 75, Left = 13;
    private double Span => Math.Max(1, ActualWidth - Left * 2);
    private double Now => clock.Elapsed.TotalSeconds;
    private bool Animate => RayMotion.Current.Allows(RayRole.Morph);
    private double X(double seconds) => Left + Span * (model.Duration > 0 ? Math.Clamp(seconds / model.Duration, 0, 1) : 0);
    public event Action<WorkSpeakerPiece, int?>? SpeakerPicked;
    internal bool IsMoving => ticking;

    public GardenStrip()
    {
        MinHeight = 132;
        ClipToBounds = true;
        Loaded += (_, _) =>
        {
            RayMotion.Current.Changed += MotionChanged;
            if (Application.Current is App app) app.ThemeChanged += InvalidateVisual;
            MotionChanged();
        };
        Unloaded += (_, _) =>
        {
            RayMotion.Current.Changed -= MotionChanged;
            if (Application.Current is App app) app.ThemeChanged -= InvalidateVisual;
            Tick(false);
        };
        MouseMove += (_, e) =>
        {
            var mark = Hit(e.GetPosition(this));
            ToolTip = mark == null ? null : Label(mark);
            Cursor = mark == null ? Cursors.Arrow : Cursors.Hand;
        };
        MouseLeftButtonUp += (_, e) => OpenMenu(e.GetPosition(this));
        MouseRightButtonUp += (_, e) => OpenMenu(e.GetPosition(this));
    }

    public bool ShowSpeakers
    {
        get => showSpeakers;
        set
        {
            if (showSpeakers == value) return;
            showSpeakers = value;
            toggleAt = Now;
            Wake();
        }
    }

    public void AddLoudness(int from, IReadOnlyList<double> values)
    {
        model.AddLoudness(from, values);
        Wake();
    }

    public void SetPlow(double atS, double durationS)
    {
        if (!started) { started = true; opened = Now; }
        if (busy) { busy = false; status = ""; resume = true; }
        model.SetPlow(atS, durationS);
        Wake();
    }

    public void AddSpeakers(IReadOnlyList<WorkSpeakerPiece> pieces)
    {
        ReadyVoice = null;
        model.AddSpeakers(pieces);
        speakerAt = Now;
        Wake();
    }

    public void Revise(IReadOnlyList<WorkSpeakerPiece> final)
    {
        ReadyVoice = null;
        changed = model.Revise(final);
        revisedAt = Now;
        Wake();
    }

    public void Finish()
    {
        model.Finish();
        Wake();
    }

    public void ShowReady(IReadOnlyList<double> loudness, IReadOnlyList<WorkSpeakerPiece> speakers)
    {
        ShowReady(loudness, speakers, model.Duration > 0 ? model.Duration : Math.Max(1, speakers.Select(p => p.EndS).DefaultIfEmpty(1).Max()));
    }

    public void ShowReady(IReadOnlyList<double> loudness, IReadOnlyList<WorkSpeakerPiece> speakers, double durationS)
    {
        model = new GardenModel();
        ReadyVoice = null;
        planted.Clear();
        model.AddLoudness(0, loudness);
        model.AddSpeakers(speakers);
        model.SetPlow(durationS, durationS);
        model.Advance(0, false);
        model.Finish();
        started = ready = true;
        busy = stopped = noSpeech = false;
        status = "";
        gardener = durationS;
        finishAt = toggleAt = revisedAt = editAt = -10;
        Wake();
    }

    public void SetQueue(int place)
    {
        status = place switch { 0 => "", 1 => "В очереди первая", 2 => "В очереди вторая", 3 => "В очереди третья", _ => $"Место в очереди — {place}" };
        if (place == 0 && busy) { busy = false; resume = true; }
        Wake();
    }

    public void ShowNoSpeech(string reason)
    {
        noSpeech = true;
        status = reason switch
        {
            "silence" => "Речи не найдено: в записи тишина",
            "sound" => "Звук есть, но речи не найдено",
            _ => "Речи не найдено"
        };
        Wake();
    }

    public void Stop(string state, string? reason)
    {
        busy = state == "skipped" && reason == "busy";
        stopped = !busy;
        if (state == "failed") { ready = true; gardener = model.Position; }
        status = reason switch
        {
            "busy" => "Ждёт: идёт звонок",
            "offline" => "Файл в облаке — откройте его, чтобы скачать",
            "missing" => "Исходного файла нет",
            _ => "Громкость посчитать не удалось. Голоса разобрать не удалось"
        };
        Wake();
    }

    private void MotionChanged()
    {
        if (!Animate)
        {
            model.Advance(0, false);
            gardener = model.Position;
            ready = model.Finished || stopped && status.StartsWith("Громкость");
            finishAt = -10;
            Tick(false);
            InvalidateVisual();
        }
        else Wake();
    }

    private void Wake()
    {
        PlayerChanged?.Invoke();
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
        bool moving = false;
        if (started && !ready && !busy && !stopped)
        {
            bool opening = !resume && now - opened < 1.28;
            moving = opening || model.Advance(dt, true);
            if (!opening)
            {
                double target = Math.Min(model.Position, model.Pieces.Select(p => p.EndS).DefaultIfEmpty(0).Max());
                gardener = Math.Min(target, gardener + model.Duration * dt * .4);
                moving |= gardener < target;
                foreach (var piece in model.Pieces.Where(p => p.StartS <= gardener))
                    planted.TryAdd(piece.StartS, now);
                moving |= planted.Values.Any(at => now - at < .19);
            }
            if (model.Finished && !moving)
            {
                if (finishAt < 0) finishAt = now;
                ready = now - finishAt >= (noSpeech ? 1.2 : 4.1);
                moving = !ready;
            }
            moving |= !model.Finished && now - speakerAt < 1.25;
        }
        moving |= now - toggleAt < 1.6 || now - revisedAt < .65 || now - editAt < 1.2;
        InvalidateVisual();
        Tick(moving);
    }

    private GardenMark? Hit(Point point) => hits.LastOrDefault(h => h.Bounds.Contains(point)).Mark;
    private static string Label(GardenMark mark)
    {
        var names = string.Join(", ", mark.Speakers.Select(s => $"Собеседник {s}"));
        return mark.Sign switch
        {
            WorkSigns.Unknown => "Не понятно, кто говорит",
            WorkSigns.Weak => $"Похоже: {names}",
            WorkSigns.Overlap => $"Говорят вместе: {names}",
            WorkSigns.Manual => $"Назначен вручную: {names}",
            _ => names
        };
    }

    private int[] Speakers => model.Pieces.SelectMany(p => p.Speakers ?? (p.Speaker is int s ? new[] { s } : [])).Distinct().Order().ToArray();

    private void OpenMenu(Point point)
    {
        var mark = Hit(point);
        if (mark == null) return;
        var menu = ContextMenus.Create(this, position: point);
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
