namespace HandySteno.Overlay;

/// <summary>Sound the player takes piece by piece. Opened, read and closed by the sound thread.</summary>
internal interface ISound : IDisposable
{
    int Rate { get; }
    int Channels { get; }

    /// <summary>Rate and channels are known after this.</summary>
    void Open();
    void Seek(double seconds);

    /// <summary>The next samples, channels in turn. Returns how many, or 0 at the end.</summary>
    int Read(short[] sound);
}
