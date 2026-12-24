using System.IO;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>
/// The player of the shown recording, one for both windows: the place, play and pause, speed, and why it is silent.
/// Everything the program can read sounds through <see cref="CallPlayer"/>. Windows (<see cref="MediaSound"/>) shows the picture
/// of a video, brought to that sound, and plays the sound itself only when the program cannot read it.
/// </summary>
internal sealed class Listening
{
    private readonly CallClient client;
    private readonly Func<bool> starting;
    private readonly CallPlayer call = new();
    private readonly MediaSound media = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    // Refused: nobody can play it. Foreign: only Windows can. Blind: Windows cannot show it.
    private readonly DispatcherTimer chase = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly HashSet<string> refused = [], foreign = [], blind = [];
    private readonly PictureSync sync = new();
    private bool loud; // Windows plays the sound itself.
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
            blind.Add(file);
            if (loud || foreign.Contains(file)) refused.Add(file);
            else if (!Playing) Ask(file);
            Changed?.Invoke();
        };
        clock.Tick += (_, _) =>
        {
            Follow(media);
            Moved?.Invoke();
        };
        chase.Tick += (_, _) => Follow(media);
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

    /// <summary>Windows cannot show this file: the window need not wait for the picture.</summary>
    internal bool Blind => client.File is { } file && blind.Count > 0 && Locate(file) is { } path && blind.Contains(path);

    // The picture is refused before anything sounded: the sound may still be fine.
    private async void Ask(string file)
    {
        if (await Task.Run(() => MediaReader.Reads(file))) return;
        refused.Add(file);
        Changed?.Invoke();
    }

    private static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>The picture is needed only while its window is seen, and it goes where the sound is.</summary>
    private void Follow(MediaSound picture)
    {
        var needed = playing == SoundFrom.Windows && !loud && picture.Playing;
        if (needed && video?.IsVisible != true) picture.Stop();
        else if (needed && picture.Opened && sync.Next(Now, picture.Position - call.Position, speed) is { } other) picture.SetSpeed(other);
        chase.IsEnabled = needed && picture.Playing && sync.Catching;
    }

    internal void PrepareVideo()
    {
        if (!HasVideo || client.File?.Source == null || !Choice.Playable || Blind) return;
        var along = playing == SoundFrom.Windows && !loud;
        if (media.Path != null && (!along || media.Playing || media.Completed)) return;
        try
        {
            media.Prepare(Soundtrack.Locate(client.File!.Source), along ? call.Position : position, speed, along, quiet: true);
            sync.Start(Now);
        }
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
        SoundFrom.Windows when loud => partStart + media.Position,
        SoundFrom.None => position,
        _ => partStart + call.Position,
    };

    public double Length => client.Project ? client.Elapsed.TotalSeconds : PlayerPlan.Length(client.Elapsed.TotalSeconds, media.Length, client.Feed);

    /// <summary>How loud it is now, from 0 to 1. Windows does not tell, so then it is whether someone speaks.</summary>
    public double Level => playing switch
    {
        SoundFrom.None => 0,
        SoundFrom.Windows when loud => PlayerPlan.Voice(client.Feed, Position) == null ? .1 : .6 + .4 * Math.Abs(Math.Sin(Environment.TickCount64 / 170.0)),
        _ => call.Level,
    };

    /// <summary>What can be heard now, or why not.</summary>
    public PlayerChoice Choice => client.Project && CurrentItem is { } item && (item.Missing || item.Away || item.Error != null)
        ? new(SoundFrom.None, item.Error?.Message ?? (item.Away ? Speech.Of("Запись в облаке. Выберите другую запись на полосе или в меню.", "The recording is in the cloud. Choose another one on the strip or in the menu.") : Speech.Of("Запись недоступна. Выберите другую запись на полосе или в меню.", "The recording is unavailable. Choose another one on the strip or in the menu.")))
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
        if (media.Path != null) media.Seek(position - partStart, speed);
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
        if (!Playing) media.Seek(position - (CurrentItem?.StartS ?? 0), speed);
        else
        {
            if (!loud) call.SetSpeed(speed);
            if (playing == SoundFrom.Windows) media.SetSpeed(loud || !media.Playing ? speed : sync.Change(Now, speed));
            if (!loud) Follow(media);
        }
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
            loud = false;
            if (from == SoundFrom.Windows)
            {
                var path = Soundtrack.Locate(SoundFile!.Source);
                loud = foreign.Contains(path);
                if (loud) media.Start(path, at - partStart, speed);
                else
                {
                    call.Start(new MediaReader(path), at - partStart, speed);
                    if (HasVideo && video?.IsVisible == true && !blind.Contains(path)) media.Start(path, at - partStart, speed, quiet: true);
                    sync.Start(Now);
                }
            }
            else call.Start(from == SoundFrom.Call ? new Soundtrack(SoundFolder!) : new Soundtrack(SoundFile!.Source), at - partStart, speed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Failed?.Invoke(client.File is { } file ? FileText.Silent(file, Soundtrack.Explain(error)) ?? PlayerPlan.WindowsCannot
                : Speech.Of("Не удалось открыть звук этой записи.", "Could not open the sound of this recording."));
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
        if (was != SoundFrom.None && !loud) call.Stop();
    }

    /// <summary>The sound itself has stopped: at the end of the file, or the device failed.</summary>
    private void Ended()
    {
        if (playing == SoundFrom.None) return;
        if (loud ? media.Playing : call.Playing) return;
        if (playing == SoundFrom.Windows && !loud && call.Unreadable && SoundFile is { } file && Locate(file) is { } path)
        {
            // The program cannot read this sound, Windows may.
            foreign.Add(path);
            loud = true;
            if (!refused.Contains(path)) media.Start(path, position - partStart, speed);
            if (media.Playing) return;
        }
        var completed = loud ? media.Completed : call.Completed;
        position = Position;
        playing = SoundFrom.None;
        clock.Stop();
        if (!loud) media.Stop();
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
