using System.Windows.Media;

namespace HandySteno.Overlay;

/// <summary>
/// Sound of a file the program does not read itself, played by Windows. Only the sound: the picture of a video is not shown.
/// The file is opened at the first play, not when the recording is shown.
/// </summary>
internal sealed class MediaSound
{
    private MediaPlayer? media;
    private string? path;
    private bool opened, playing;
    private double from, speed = 1;

    /// <summary>Started or stopped, also at the end of the file.</summary>
    public event Action? Changed;

    /// <summary>Windows cannot play this file.</summary>
    public event Action<string>? Refused;

    public bool Playing => playing;

    public double Position => opened ? media!.Position.TotalSeconds : from;

    /// <summary>Known once Windows has opened the file.</summary>
    public double? Length => opened && media!.NaturalDuration.HasTimeSpan ? media.NaturalDuration.TimeSpan.TotalSeconds : null;

    public string? Path => path;

    public void Start(string file, double at, double rate)
    {
        if (file != path) Close();
        (path, from, speed, playing) = (file, at, rate, true);
        if (media == null)
        {
            media = new MediaPlayer { ScrubbingEnabled = false };
            media.MediaOpened += (_, _) =>
            {
                opened = true;
                if (playing) Go();
                Changed?.Invoke();
            };
            media.MediaEnded += (_, _) =>
            {
                media.Pause();
                playing = false;
                Changed?.Invoke();
            };
            media.MediaFailed += (_, _) =>
            {
                var refused = path!;
                Close();
                Changed?.Invoke();
                Refused?.Invoke(refused);
            };
            media.Open(new Uri(file));
        }
        else if (opened) Go();
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (!playing) return;
        if (opened)
        {
            from = media!.Position.TotalSeconds;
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
    }

    private void Go()
    {
        media!.SpeedRatio = speed;
        media.Position = TimeSpan.FromSeconds(from);
        media.Play();
    }
}
