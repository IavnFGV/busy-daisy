using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// Windows plays a file: the picture of a video, silent, or also the sound when the program cannot read it itself.
/// The file is opened at the first play or when the video window needs a paused picture.
/// </summary>
internal sealed class MediaSound
{
    private MediaPlayer? media;
    private string? path;
    private bool opened, silent;
    private readonly MediaTransport transport = new();
    private bool playing { get => transport.Playing; set => transport.Playing = value; }

    /// <summary>Started or stopped, also at the end of the file.</summary>
    public event Action? Changed;

    /// <summary>Windows cannot play this file.</summary>
    public event Action<string>? Refused;

    public bool Playing => playing;
    public MediaPlayer? Player => media;
    public bool Opened => opened;
    public bool Completed { get; private set; }

    public double Position => opened ? media!.Position.TotalSeconds : transport.Position;

    /// <summary>Known once Windows has opened the file.</summary>
    public double? Length => opened && media!.NaturalDuration.HasTimeSpan ? media.NaturalDuration.TimeSpan.TotalSeconds : null;

    public string? Path => path;

    /// <param name="quiet">Only the picture: the sound comes from <see cref="CallPlayer"/>.</param>
    public void Start(string file, double at, double rate, bool quiet = false) => Prepare(file, at, rate, true, quiet);

    public void Prepare(string file, double at, double rate, bool play = false, bool quiet = false)
    {
        Completed = false;
        if (file != path) Close();
        (path, silent) = (file, quiet);
        if (opened) media!.Volume = Volume;
        transport.Prepare(at, rate, play);
        if (media == null)
        {
            media = new MediaPlayer { ScrubbingEnabled = true, Volume = 0 };
            var current = media;
            media.MediaOpened += (_, _) =>
            {
                if (media != current) return;
                opened = true;
                Go();
                media.Volume = Volume;
                Changed?.Invoke();
            };
            media.MediaEnded += (_, _) =>
            {
                if (media != current) return;
                media.Pause();
                Completed = true;
                playing = false;
                Changed?.Invoke();
            };
            media.MediaFailed += (_, _) =>
            {
                if (media != current) return;
                var refused = path!;
                Close();
                Changed?.Invoke();
                Refused?.Invoke(refused);
            };
            media.Open(new Uri(file));
            // Some Windows decoders finish opening only after the transport starts.
            // Keep it silent until MediaOpened applies the pending position and pause.
            media.Play();
        }
        else if (opened) Go();
        Changed?.Invoke();
    }

    private double Volume => silent ? 0 : .5;

    public void Seek(double at, double rate)
    {
        transport.Seek(at, rate);
        if (opened) Go();
    }

    /// <summary>Another speed while it sounds, without a stop.</summary>
    public void SetSpeed(double rate)
    {
        transport.SetSpeed(rate);
        if (opened) media!.SpeedRatio = rate;
    }

    public void Stop()
    {
        if (!playing) return;
        if (opened)
        {
            transport.Seek(media!.Position.TotalSeconds, transport.Speed);
            media.Pause();
        }
        playing = false;
        Changed?.Invoke();
    }

    /// <summary>Lets the file go: another recording is shown.</summary>
    public void Close()
    {
        if (media != null)
        {
            media.Close();
            media = null;
        }
        (path, opened, playing) = (null, false, false);
        Completed = false;
    }

    private void Go()
    {
        media!.SpeedRatio = transport.Speed;
        media.Position = TimeSpan.FromSeconds(transport.Position);
        if (playing) media.Play();
        else media.Pause();
    }
}
