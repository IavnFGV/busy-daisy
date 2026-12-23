using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace HandySteno.Overlay;

/// <summary>
/// Plays a saved call, or a WAV of the same kind, through the usual speakers, faster if asked.
/// Whether it may sound at all is decided by <see cref="Listening"/>: never during a call.
/// </summary>
internal sealed class CallPlayer
{
    // Whole pieces of the stretch, 60 ms each: together they are how late another speed is heard.
    private const int Buffers = 4, BufferSamples = 960;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Thread? thread;
    private AutoResetEvent? wake;
    private volatile bool stopping, ended;
    private volatile string? trouble;
    private volatile float level;
    private double wanted = 1;
    private PlayedPlace place = new(0, 1);
    private long played;

    public CallPlayer() => clock.Tick += (_, _) =>
    {
        if (ended) Finish();
    };

    /// <summary>Started or stopped, also at the end of the sound.</summary>
    public event Action? Changed;
    public event Action<string>? Failed;

    public bool Playing => thread != null;
    public bool Completed => ended && !stopping && trouble == null;

    /// <summary>The place in the recording, also after the sound has stopped.</summary>
    public double Position => place.At(Interlocked.Read(ref played));

    /// <summary>The peak of what sounds now, from 0 to 1.</summary>
    public double Level => Playing ? level : 0;

    /// <summary>Takes the sound and closes it when done.</summary>
    public void Start(Soundtrack sound, double from, double rate)
    {
        Stop();
        sound.Seek(from);
        (place, wanted, played, stopping, ended, trouble, level) = (new(from, rate), rate, 0, false, false, null, 0);
        wake = new AutoResetEvent(false);
        var (stretch, track) = (new SpeechStretch(rate), place);
        thread = new Thread(() => Play(sound, stretch, track, wake)) { IsBackground = true, Name = "player" };
        thread.Start();
        clock.Start();
        Changed?.Invoke();
    }

    /// <summary>Another speed without a break: what is already with the device sounds as it was, the rest goes at the new speed.</summary>
    public void SetSpeed(double rate) => Volatile.Write(ref wanted, rate);

    /// <summary>When this returns, the files are closed.</summary>
    public void Stop()
    {
        if (!Playing) return;
        stopping = true;
        wake!.Set();
        Finish();
    }

    private void Finish()
    {
        clock.Stop();
        thread!.Join();
        wake!.Dispose();
        (thread, wake) = (null, null);
        Changed?.Invoke();
        if (trouble != null) Failed?.Invoke(trouble);
    }

    // The thread

    private void Play(Soundtrack sound, SpeechStretch stretch, PlayedPlace track, AutoResetEvent ready)
    {
        var headers = new List<IntPtr>();
        var device = IntPtr.Zero;
        try
        {
            var format = new WaveFormat { Tag = 1, Channels = 1, Rate = Soundtrack.Rate, BytesPerSecond = Soundtrack.Rate * 2, Block = 2, Bits = 16 };
            const uint signalEvent = 0x50000, anyDevice = uint.MaxValue;
            if (waveOutOpen(out device, anyDevice, ref format, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, signalEvent) != 0)
            {
                device = IntPtr.Zero;
                trouble = "Не удалось включить звук. Проверьте, подключены ли динамики или наушники.";
                return;
            }
            var size = Marshal.SizeOf<WaveHeader>();
            for (var i = 0; i < Buffers; i++)
            {
                var header = Marshal.AllocHGlobal(size + BufferSamples * 2);
                headers.Add(header);
                Marshal.StructureToPtr(new WaveHeader { Data = header + size, Length = BufferSamples * 2 }, header, false);
                Check(waveOutPrepareHeader(device, header, size));
            }
            var samples = new short[BufferSamples];
            var scratch = new short[BufferSamples];
            var peaks = new Dictionary<IntPtr, float>();
            var free = new Queue<IntPtr>(headers);
            var queued = new Queue<IntPtr>();
            var (more, read) = (true, true);
            long written = 0;
            while (!stopping && (more || queued.Count > 0))
            {
                while (more && free.Count > 0)
                {
                    var rate = Volatile.Read(ref wanted);
                    if (rate != stretch.Speed)
                    {
                        stretch.Change(rate);
                        track.Change(written, rate);
                    }
                    more = Fill(sound, stretch, samples, scratch, ref read) > 0;
                    if (!more) break;
                    written += samples.Length;
                    var header = free.Dequeue();
                    Marshal.Copy(samples, 0, header + size, samples.Length);
                    peaks[header] = samples.Max(sample => Math.Abs((float)sample)) / short.MaxValue;
                    Check(waveOutWrite(device, header, size));
                    queued.Enqueue(header);
                }
                ready.WaitOne(50);
                while (queued.Count > 0 && (Marshal.PtrToStructure<WaveHeader>(queued.Peek()).Flags & 1) != 0) free.Enqueue(queued.Dequeue());
                level = queued.Count > 0 ? peaks[queued.Peek()] : 0;
                var time = new WaveTime { Type = 2 }; // In samples.
                if (waveOutGetPosition(device, ref time, Marshal.SizeOf<WaveTime>()) == 0 && time.Type == 2)
                    Interlocked.Exchange(ref played, time.Value);
            }
        }
        catch (Exception error) when (error is IOException or ExternalException) { trouble = "Звук прервался."; }
        finally
        {
            if (device != IntPtr.Zero)
            {
                waveOutReset(device);
                foreach (var header in headers) waveOutUnprepareHeader(device, header, Marshal.SizeOf<WaveHeader>());
                waveOutClose(device);
            }
            foreach (var header in headers) Marshal.FreeHGlobal(header);
            sound.Dispose();
            ended = true;
        }
    }

    /// <summary>The next buffer at the present speed. Returns 0 at the end; the rest of the buffer is silent.</summary>
    /// <param name="more">The recording has not been read to its end.</param>
    private static int Fill(Soundtrack sound, SpeechStretch stretch, short[] samples, short[] scratch, ref bool more)
    {
        Array.Clear(samples);
        var filled = 0;
        while (filled < samples.Length)
        {
            var taken = stretch.Take(samples.AsSpan(filled));
            filled += taken;
            if (taken > 0) continue;
            if (!more) break;
            var read = sound.Read(scratch);
            more = read > 0;
            stretch.Add(more ? scratch.AsSpan(0, read) : new short[SpeechStretch.Rest]);
        }
        return filled;
    }

    private static void Check(uint result)
    {
        if (result != 0) throw new ExternalException("waveOut", (int)result);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Block, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint Length, Recorded;
        public IntPtr User;
        public uint Flags, Loops;
        public IntPtr Next, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveTime
    {
        public uint Type, Value, Rest;
    }

    [DllImport("winmm.dll")] private static extern uint waveOutOpen(out IntPtr device, uint id, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern uint waveOutWrite(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern uint waveOutGetPosition(IntPtr device, ref WaveTime time, int size);
    [DllImport("winmm.dll")] private static extern uint waveOutReset(IntPtr device);
    [DllImport("winmm.dll")] private static extern uint waveOutClose(IntPtr device);
}
