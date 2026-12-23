using System.IO;
using System.Runtime.InteropServices;

namespace HandySteno.Overlay;

/// <summary>The sound of a video, MP3, M4A and whatever else Windows can decode, read on the go: nothing is written to the disk.</summary>
internal sealed class MediaReader(string path) : ISound
{
    private const int AnyStream = -2, FirstAudio = -3, EndOfStream = 2;
    private static readonly Guid
        MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        Audio = new("73647561-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"),
        ChannelCount = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), SampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private IMFSourceReader? reader;
    private short[] piece = [];
    private int at, count, inside; // Channels inside the file; more than two are mixed down.
    private long skipTo; // 100 ns: the file goes to a place a little before the asked one.
    private bool started, ended;

    public int Rate { get; private set; }
    public int Channels { get; private set; }

    public void Open()
    {
        Check(MFStartup(0x20070, 1));
        started = true;
        Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out reader));
        Check(reader.SetStreamSelection(AnyStream, false));
        Check(reader.SetStreamSelection(FirstAudio, true));
        Check(MFCreateMediaType(out var wanted));
        Check(wanted.SetGUID(MajorType, Audio));
        Check(wanted.SetGUID(SubType, Pcm));
        Check(wanted.SetUINT32(BitsPerSample, 16));
        Check(reader.SetCurrentMediaType(FirstAudio, IntPtr.Zero, wanted));
        Describe();
    }

    private void Describe()
    {
        Check(reader!.GetCurrentMediaType(FirstAudio, out var type));
        Check(type.GetUINT32(ChannelCount, out inside));
        Check(type.GetUINT32(SampleRate, out var rate));
        Marshal.ReleaseComObject(type);
        (Rate, Channels) = (rate, Math.Min(inside, 2));
        if (rate <= 0 || inside <= 0) throw new InvalidDataException();
    }

    /// <summary>Whether the sound of this file can be read at all.</summary>
    public static bool Reads(string path)
    {
        using var sound = new MediaReader(path);
        try
        {
            sound.Open();
            return true;
        }
        catch (Exception error) when (IsRefusal(error)) { return false; }
    }

    public static bool IsRefusal(Exception error) => error is ExternalException or IOException or InvalidDataException or InvalidCastException;

    public void Seek(double seconds)
    {
        skipTo = (long)(Math.Max(0, seconds) * 1e7);
        var place = new Variant { Type = 20, Value = skipTo }; // VT_I8
        Check(reader!.SetCurrentPosition(Guid.Empty, ref place));
        (at, count, ended) = (0, 0, false);
    }

    public int Read(short[] sound)
    {
        var written = 0;
        while (written < sound.Length && (at < count || Next()))
        {
            var part = Math.Min(sound.Length - written, count - at);
            Array.Copy(piece, at, sound, written, part);
            (at, written) = (at + part, written + part);
        }
        Array.Clear(sound, written, sound.Length - written);
        return written;
    }

    /// <summary>The next decoded piece.</summary>
    private bool Next()
    {
        while (!ended)
        {
            Check(reader!.ReadSample(FirstAudio, 0, out _, out var flags, out var time, out var sample));
            ended = (flags & EndOfStream) != 0;
            if (sample == null) continue;
            Check(sample.ConvertToContiguousBuffer(out var buffer));
            Check(buffer.Lock(out var data, out _, out var size));
            var raw = new short[size / 2];
            Marshal.Copy(data, raw, 0, raw.Length);
            buffer.Unlock();
            Marshal.ReleaseComObject(buffer);
            Marshal.ReleaseComObject(sample);
            piece = inside > 2 ? Mix(raw) : raw;
            count = piece.Length;
            var early = (long)Math.Round((skipTo - time) * (double)Rate / 1e7) * Channels;
            at = (int)Math.Clamp(early, 0, count);
            if (at < count) return true;
        }
        return false;
    }

    // Left and right with half of every other channel: speech is usually in the middle one.
    private short[] Mix(short[] raw)
    {
        var mixed = new short[raw.Length / inside * 2];
        for (var frame = 0; frame < mixed.Length / 2; frame++)
        {
            var rest = 0.0;
            for (var channel = 2; channel < inside; channel++) rest += raw[frame * inside + channel];
            for (var side = 0; side < 2; side++)
                mixed[frame * 2 + side] = (short)Math.Clamp(raw[frame * inside + side] * .6 + rest * .4, short.MinValue, short.MaxValue);
        }
        return mixed;
    }

    public void Dispose()
    {
        if (reader != null) Marshal.ReleaseComObject(reader);
        reader = null;
        if (started) MFShutdown();
        started = false;
    }

    private static void Check(int result)
    {
        if (result < 0) throw new ExternalException("Media Foundation", result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Variant
    {
        public ushort Type, R1, R2, R3;
        public long Value;
        public IntPtr Rest;
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IMFMediaType type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IMFSourceReader reader);

    // Only what is called has its real name; the order is that of the Windows headers.
    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        void GetStreamSelection();
        [PreserveSig] int SetStreamSelection(int stream, [MarshalAs(UnmanagedType.Bool)] bool selected);
        void GetNativeMediaType();
        [PreserveSig] int GetCurrentMediaType(int stream, out IMFMediaType type);
        [PreserveSig] int SetCurrentMediaType(int stream, IntPtr reserved, IMFMediaType type);
        [PreserveSig] int SetCurrentPosition([MarshalAs(UnmanagedType.LPStruct)] Guid format, ref Variant position);
        [PreserveSig] int ReadSample(int stream, int control, out int actual, out int flags, out long time, out IMFSample? sample);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare();
        [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int value);
        void GetUINT64(); void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString();
        void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        [PreserveSig] int SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, int value);
        void SetUINT64(); void SetDouble();
        [PreserveSig] int SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        void A01(); void A02(); void A03(); void A04(); void A05(); void A06(); void A07(); void A08(); void A09(); void A10();
        void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19(); void A20();
        void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29(); void A30();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime(); void SetSampleTime();
        void GetSampleDuration(); void SetSampleDuration(); void GetBufferCount(); void GetBufferByIndex();
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr data, out int max, out int size);
        [PreserveSig] int Unlock();
    }
}
