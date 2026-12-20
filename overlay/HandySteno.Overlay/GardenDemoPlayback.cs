using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace HandySteno.Overlay;

internal sealed class GardenDemoPlayback
{
    internal static GardenDemoPlayback? Current { get; private set; }
    private readonly GardenDemoStream stream = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private string? onlyCall;

    internal static void Start(string? onlyCall = null)
    {
        if (Current != null) return;
        var playback = Current = new GardenDemoPlayback { onlyCall = onlyCall };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            bool finished = playback.clock.Elapsed.TotalSeconds >= playback.stream.End;
            foreach (var window in Application.Current.Windows.OfType<MinutesWindow>())
                if (window.Player.IsVisible) window.Player.Draw();
            if (finished) timer.Stop();
        };
        timer.Start();
    }

    internal bool Contains(string? call) => (onlyCall == null || onlyCall == call) && stream.Contains(call);

    internal int Draw(GardenStrip garden, string call, int cursor)
    {
        double now = clock.Elapsed.TotalSeconds;
        var events = stream.Events.Where(e => e.Call == call && e.Time <= now).ToArray();
        if (cursor == 0 && events.LastOrDefault() is { Action: GardenDemoAction.Finish } finished && call != GardenDemoStream.Silence)
        {
            garden.ShowReady(events.Where(e => e.Action == GardenDemoAction.Loudness).SelectMany(e => e.Values!).ToArray(),
                events.LastOrDefault(e => e.Action == GardenDemoAction.Revise)?.Pieces ?? [], finished.Duration);
            return events.Length;
        }
        foreach (var e in events.Skip(cursor))
        {
            switch (e.Action)
            {
                case GardenDemoAction.Queue: garden.SetQueue(e.Number); break;
                case GardenDemoAction.Loudness: garden.AddLoudness(e.Number, e.Values!); break;
                case GardenDemoAction.Plow: garden.SetPlow(e.At, e.Duration); break;
                case GardenDemoAction.Speakers: garden.AddSpeakers(e.Pieces!); break;
                case GardenDemoAction.Revise: garden.Revise(e.Pieces!); break;
                case GardenDemoAction.Finish: garden.Finish(); break;
                case GardenDemoAction.Stop:
                    if (e.State == "failed" || e.Reason == "busy" && cursor == 0) garden.RestoreDemoProgress();
                    garden.Stop(e.State!, e.Reason);
                    break;
                case GardenDemoAction.NoSpeech: garden.ShowNoSpeech(e.Reason!); break;
            }
        }
        return events.Length;
    }
}
