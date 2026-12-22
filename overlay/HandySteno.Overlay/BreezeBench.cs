using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// How smooth the breeze is: --player --breeze-bench folder [--software]. Invented recordings, a hand that runs along the scale.
/// The time of OnRender does not hold the render thread of WPF, so the intervals between frames are measured too.
/// </summary>
internal sealed class BreezeBench(MinutesWindow window)
{
    // --view playing measures one of them.
    private static readonly string[] Views = Environment.GetCommandLineArgs() is var args && Array.IndexOf(args, "--view") is var at and >= 0 && at + 1 < args.Length
        ? [args[at + 1]] : ["plain", "loupe", "fisheye", "playing"];
    private const double Warm = .6, Measured = 3, HandSpeed = 900;
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    /// <summary>Set only while the bench runs.</summary>
    internal static BreezeBench? Current { get; private set; }

    private readonly List<double> paints = [], intervals = [];
    private double paintedInFrame;
    private bool counting;

    internal void Painted(long since)
    {
        if (counting) paintedInFrame += Stopwatch.GetElapsedTime(since).TotalMilliseconds;
    }

    public async Task Run(string folder)
    {
        Directory.CreateDirectory(folder);
        if (Environment.GetCommandLineArgs().Contains("--software")) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        // The real mouse must not take part.
        window.IsHitTestVisible = false;
        var app = (App)Application.Current;
        var garden = window.Player.Garden;
        var table = new StringBuilder();
        table.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"tier {RenderCapability.Tier >> 16}, {RenderOptions.ProcessRenderMode}, scale {VisualTreeHelper.GetDpi(window).DpiScaleX}, processors {Environment.ProcessorCount}"));
        table.AppendLine("recording;width;view;frames;fps;frame_median_ms;frame_p95_ms;frame_worst_ms;render_median_ms;render_p95_ms;ui_cpu_ms_per_frame;other_cpu_ms_per_frame;cpu_percent_of_core;alloc_kb_per_frame");
        Current = this;
        string previous = app.Options.ScaleZoomMode;
        try
        {
            foreach (var (name, length, count) in new[] { ("short", 95d, 10), ("long", 10800d, 2400) })
                foreach (double width in new[] { 420d, 1380 })
                {
                    window.Width = Math.Max(1180, width + 60);
                    window.Player.Width = width;
                    Show(garden, length, count);
                    foreach (var view in Views)
                    {
                        garden.ResetZoom();
                        app.ChooseScaleZoom(view == "fisheye" ? "fisheye" : "loupe");
                        await Task.Delay(200);
                        garden.IsPlaying = () => view == "playing";
                        garden.PlaybackTime = length * .4;
                        garden.Rustle();
                        table.AppendLine($"{name};{garden.ActualWidth:0};{view};" + await Measure(garden, view == "plain" ? -20 : 96, view != "playing"));
                    }
                }
        }
        finally
        {
            Current = null;
            garden.IsPlaying = () => false;
            garden.ResetZoom();
            app.ChooseScaleZoom(previous);
        }
        await File.WriteAllTextAsync(Path.Combine(folder, "breeze.csv"), table.ToString());
    }

    private static void Show(GardenStrip garden, double length, int count)
    {
        var random = new Random(7);
        var rows = new List<FeedRow>();
        double step = length / count;
        for (int i = 0; i < count; i++)
        {
            int? speaker = random.Next(12) == 0 ? null : random.Next(5) < 3 && i > 0 ? rows[^1].Part.Speaker : random.Next(1, 6);
            rows.Add(new(i + 1, Tracks.System, i, new(0, i * step, (i + .6 + .35 * random.NextDouble()) * step, "", speaker, "",
                speaker == null ? "unknown" : "certain", null, false, false, false, false)));
        }
        var peaks = Enumerable.Range(0, GardenData.Count).Select(i => .25 + .6 * Math.Abs(Math.Sin(i * .173) * Math.Cos(i * .061))).ToArray();
        garden.ShowReady(peaks, PlayerPlan.GardenSpeakers(rows, length), length);
        garden.ReadyVoice = PlayerPlan.VoiceOf(rows);
    }

    private async Task<string> Measure(GardenStrip garden, double y, bool byHand)
    {
        var clock = Stopwatch.StartNew();
        var last = TimeSpan.MinValue;
        double lastAt = 0;
        intervals.Clear();
        paints.Clear();
        paintedInFrame = 0;
        void Frame(object? sender, EventArgs e)
        {
            var at = ((RenderingEventArgs)e).RenderingTime;
            if (at == last) return;
            last = at;
            double now = clock.Elapsed.TotalMilliseconds;
            if (counting)
            {
                intervals.Add(now - lastAt);
                paints.Add(paintedInFrame);
            }
            paintedInFrame = 0;
            lastAt = now;
        }
        // Like a mouse of 125 Hz: moves wait their turn behind drawing and do not pile up.
        int waiting = 0;
        using var hand = new Timer(_ =>
        {
            if (!byHand || Interlocked.Exchange(ref waiting, 1) == 1) return;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                Volatile.Write(ref waiting, 0);
                double path = garden.ActualWidth - 40, run = clock.Elapsed.TotalSeconds * HandSpeed % (2 * path);
                var point = new Point(20 + (run < path ? run : 2 * path - run), y);
                var root = (UIElement)window.Content;
                VisualTreeHelper.HitTest(root, garden.TranslatePoint(point, root));
                garden.PointerMoved(point);
            });
        }, null, 0, 8);
        CompositionTarget.Rendering += Frame;
        await Task.Delay(TimeSpan.FromSeconds(Warm));
        var process = Process.GetCurrentProcess();
        TimeSpan Ui() { process.Refresh(); return process.Threads.Cast<ProcessThread>().Single(t => t.Id == GetCurrentThreadId()).TotalProcessorTime; }
        GC.Collect();
        var (ui, all, allocated, began) = (Ui(), process.TotalProcessorTime, GC.GetAllocatedBytesForCurrentThread(), clock.Elapsed);
        counting = true;
        await Task.Delay(TimeSpan.FromSeconds(Measured));
        counting = false;
        double uiMs = (Ui() - ui).TotalMilliseconds, allMs = (process.TotalProcessorTime - all).TotalMilliseconds, wall = (clock.Elapsed - began).TotalMilliseconds;
        double kb = (GC.GetAllocatedBytesForCurrentThread() - allocated) / 1024.0;
        CompositionTarget.Rendering -= Frame;
        int frames = Math.Max(1, intervals.Count);
        return string.Create(CultureInfo.InvariantCulture, $"{intervals.Count};{frames * 1000 / wall:0};{At(intervals, .5):0.0};{At(intervals, .95):0.0};{At(intervals, 1):0.0};" +
            $"{At(paints, .5):0.00};{At(paints, .95):0.00};{uiMs / frames:0.0};{(allMs - uiMs) / frames:0.0};{allMs / wall * 100:0};{kb / frames:0}");
    }

    private static double At(List<double> values, double part) =>
        values.Count == 0 ? 0 : values.Order().ElementAt((int)Math.Min(values.Count - 1, part * values.Count));
}
