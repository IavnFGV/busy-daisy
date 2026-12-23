using System.IO;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// The player of the shown recording, one for both windows: the place, play and pause, speed, and why it is silent.
/// A call is read by <see cref="CallPlayer"/>, other files by Windows through <see cref="MediaSound"/>.
/// </summary>
internal sealed class Listening
{
    private readonly CallClient client;
    private readonly Func<bool> starting;
    private readonly CallPlayer call = new();
    private readonly MediaSound media = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly HashSet<string> refused = [];
    private string? shown;
    private FileSource? shownSource;
    private VideoWindow? video;
    internal FeedView? SpeakerFeed { get; set; }
    private double position, speed = 1, partStart;
    private SavedCall? CurrentItem => client.Project ? ProjectTimeline.At(client.Items, position) : null;
    private string? SoundFolder => client.Project ? CurrentItem?.Folder : client.Folder;
    private FileWork? SoundFile => client.Project ? CurrentItem?.File : client.File;
    private SoundFrom playing;
    private IReadOnlyList<SavedCall>? knownItems;

    public Listening(CallClient client, Func<bool> starting)
    {
        (this.client, this.starting) = (client, starting);
        call.Changed += Ended;
        call.Failed += message => Failed?.Invoke(message);
        media.Changed += () => { Ended(); Changed?.Invoke(); };
        media.Refused += file =>
        {
            refused.Add(file);
            Changed?.Invoke();
        };
        clock.Tick += (_, _) => Moved?.Invoke();
    }

    /// <summary>Started, stopped, another speed or another reason to be silent.</summary>
    public event Action? Changed;
    internal Action? BeforePlay { get; set; }
    internal event Action? PlayingStarted;

    /// <summary>The place has moved on while it sounds.</summary>
    public event Action? Moved;

    public event Action<string>? Failed;

    /// <summary>The user has chosen a place: the text follows the sound again.</summary>
    public event Action? Jumped;

    public bool HasVideo => VideoPlan.Button(client.Kind, starting() || client.Phase != Phase.Done);
    internal MediaSound Media => media;
    internal bool Recording => starting() || client.Phase != Phase.Done;

    /// <param name="button">Where the window flies out of and back into (transitions 29 and 30).</param>
    public void OpenVideo(Func<System.Windows.Rect?>? button = null)
    {
        if (!HasVideo) return;
        video ??= new VideoWindow(client, this);
        video.Open(button);
    }

    public void CloseVideo() => video?.CloseForGood();

    internal VideoWindow? Video => video;

    internal void PrepareVideo()
    {
        if (!HasVideo || client.File?.Source == null || media.Path != null || !Choice.Playable) return;
        try { media.Prepare(Soundtrack.Locate(client.File!.Source), position, speed); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Failed?.Invoke(VideoPlan.Cannot);
        }
    }

    public bool Playing => playing != SoundFrom.None;

    public double Speed => speed;

    /// <summary>The place has been chosen or heard in this recording: the row there can be marked.</summary>
    public bool Placed { get; private set; }

    public double Position => playing switch
    {
        SoundFrom.Windows => partStart + media.Position,
        SoundFrom.None => position,
        _ => partStart + call.Position,
    };

    public double Length => client.Project ? client.Elapsed.TotalSeconds : PlayerPlan.Length(client.Elapsed.TotalSeconds, media.Length, client.Feed);

    /// <summary>How loud it is now, from 0 to 1. Windows does not tell, so then it is whether someone speaks.</summary>
    public double Level => playing switch
    {
        SoundFrom.None => 0,
        SoundFrom.Windows => PlayerPlan.Voice(client.Feed, Position) == null ? .1 : .6 + .4 * Math.Abs(Math.Sin(Environment.TickCount64 / 170.0)),
        _ => call.Level,
    };

    /// <summary>What can be heard now, or why not.</summary>
    public PlayerChoice Choice => client.Project && CurrentItem is { } item && (item.Missing || item.Away || item.Error != null)
        ? new(SoundFrom.None, item.Error?.Message ?? (item.Away ? "Запись в облаке. Выберите другую запись на полосе или в меню." : "Запись недоступна. Выберите другую запись на полосе или в меню."))
        : PlayerPlan.Choose(Facts());

    private PlayerFacts Facts()
    {
        var folder = SoundFolder;
        if (client.Project && (CurrentItem == null || CurrentItem.Missing || CurrentItem.Away || CurrentItem.Error != null))
            return new(false, null);
        var recording = starting() || client.Phase != Phase.Done;
        if (recording || folder == null) return new(recording, folder);
        if (SoundFile is { } file)
        {
            var problem = Soundtrack.Problem(file);
            var failed = (problem is { Code: "format" } || (client.Project ? CurrentItem?.Kind : client.Kind) == "video") && Locate(file) is { } path && refused.Contains(path);
            return new(false, folder, file, Source: problem, WindowsFailed: failed, Video: (client.Project ? CurrentItem?.Kind : client.Kind) == "video");
        }
        var sound = Soundtrack.Files(folder).Any();
        return new(false, folder, CallSound: sound, SoundRemoved: !sound && Soundtrack.Removed(folder));
    }

    private static string? Locate(FileWork file)
    {
        try { return Soundtrack.Locate(file.Source); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public void Toggle()
    {
        if (Playing) Pause();
        else Play();
    }

    public void Play()
    {
        Follow();
        var choice = Choice;
        if (!choice.Playable)
        {
            if (choice.Message != null) Failed?.Invoke(choice.Message);
            return;
        }
        Placed = true;
        var from = PlayerPlan.Clamp(position, Length);
        if (from >= Length - .2) from = 0; // From the end, it starts again.
        Begin(choice.From, from);
    }

    public void Pause()
    {
        if (!Playing) return;
        position = Position;
        Halt();
        Changed?.Invoke();
    }

    /// <summary>Moves to a place. What sounds goes on from there.</summary>
    public void Go(double seconds)
    {
        Follow();
        var again = Playing;
        Placed = true;
        if (again) Halt();
        position = PlayerPlan.Clamp(seconds, Length);
        Jumped?.Invoke();
        if (again && Choice.Playable) Begin(Choice.From, position);
        else
        {
            media.Seek(position - (CurrentItem?.StartS ?? 0), speed);
            Changed?.Invoke();
            Moved?.Invoke();
        }
    }

    public void Nudge(int steps) => Go(PlayerPlan.Nudge(Position, steps, Length));

    public void NextSpeed()
    {
        speed = PlayerPlan.NextSpeed(speed);
        // On the way, without a stop and a new start: that would cut the sound.
        if (playing == SoundFrom.Windows) media.SetSpeed(speed);
        else if (Playing) call.SetSpeed(speed);
        else media.Seek(position - (CurrentItem?.StartS ?? 0), speed);
        Changed?.Invoke();
    }

    /// <summary>Silence at once: a recording begins, a window closes, files are thrown away.</summary>
    public void Stop() => Pause();

    public void Release()
    {
        Stop();
        CloseVideo();
        media.Close();
    }

    /// <summary>The shown recording has changed or a call has begun: what sounded stops, a new one starts from its beginning.</summary>
    public void Follow()
    {
        if (shown == client.Id && client.Project && knownItems != client.Items)
        {
            var keptPosition = ProjectTimeline.Preserve(knownItems ?? [], client.Items, Position);
            var wasPlaying = Playing;
            Halt();
            media.Close();
            position = keptPosition;
            if (wasPlaying && Choice.Playable) Begin(Choice.From, position);
        }
        knownItems = client.Items;
        if (shown != client.Id || shownSource != client.File?.Source)
        {
            Halt();
            media.Close();
            (shown, position, Placed) = (client.Id, 0, false);
            shownSource = client.File?.Source;
            Changed?.Invoke();
        }
        else if (Playing && Recording) Pause();
        if (Recording) media.Close();
    }

    private void Begin(SoundFrom from, double at)
    {
        if (from == SoundFrom.None) { Changed?.Invoke(); return; }
        BeforePlay?.Invoke();
        PlayingStarted?.Invoke();
        position = at;
        try
        {
            partStart = CurrentItem?.StartS ?? 0;
            if (from == SoundFrom.Windows) media.Start(Soundtrack.Locate(SoundFile!.Source), at - partStart, speed);
            else call.Start(from == SoundFrom.Call ? new Soundtrack(SoundFolder!) : new Soundtrack(SoundFile!.Source), at - partStart, speed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Failed?.Invoke(client.File is { } file ? FileText.Silent(file, Soundtrack.Explain(error)) ?? PlayerPlan.WindowsCannot
                : "Не удалось открыть звук этой записи.");
            Changed?.Invoke();
            return;
        }
        playing = from;
        clock.Start();
        Changed?.Invoke();
    }

    private void Halt()
    {
        var was = playing;
        playing = SoundFrom.None;
        clock.Stop();
        if (was == SoundFrom.Windows) media.Stop();
        else if (was != SoundFrom.None) call.Stop();
    }

    /// <summary>The sound itself has stopped: at the end of the file, or the device failed.</summary>
    private void Ended()
    {
        if (playing == SoundFrom.None) return;
        var still = playing == SoundFrom.Windows ? media.Playing : call.Playing;
        if (still) return;
        var completed = playing == SoundFrom.Windows ? media.Completed : call.Completed;
        position = partStart + (playing == SoundFrom.Windows ? media.Position : call.Position);
        playing = SoundFrom.None;
        clock.Stop();
        if (client.Project && completed)
        {
            var ended = ProjectTimeline.At(client.Items, partStart);
            if (ended != null && client.Items.SkipWhile(item => item.Id != ended.Id).Skip(1).FirstOrDefault() is { } next)
            {
                position = next.StartS;
                media.Close();
                if (Choice.Playable) Begin(Choice.From, position);
                else if (Choice.Message is { } message) Failed?.Invoke(message);
            }
        }
        Changed?.Invoke();
    }
}
