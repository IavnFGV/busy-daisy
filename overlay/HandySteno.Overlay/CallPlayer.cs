using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Plays a saved call through the usual speakers. Never during a call: that sound would get into the recording.</summary>
internal sealed class CallPlayer
{
    private const int Buffers = 4, BufferSamples = Soundtrack.Rate / 10;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Thread? thread;
    private AutoResetEvent? wake;
    private volatile bool stopping, ended;
    private volatile string? trouble;
    private double begin;
    private long played;

    public CallPlayer() => clock.Tick += (_, _) =>
    {
        if (ended) Finish();
        else Moved?.Invoke();
    };

    /// <summary>Started or stopped.</summary>
    public event Action? Changed;
    /// <summary>The place has moved on.</summary>
    public event Action? Moved;
    public event Action<string>? Failed;

    /// <summary>Asked before every sound, whichever button was pressed.</summary>
    public required Func<bool> Allowed { get; init; }

    public bool Playing => thread != null;
    public string? Folder { get; private set; }
    /// <summary>What the user has pressed to hear this.</summary>
    public string? Key { get; private set; }
    public double Position => begin + Interlocked.Read(ref played) / (double)Soundtrack.Rate;

    /// <summary>The same button stops what it has started.</summary>
    /// <param name="file">The sound is here and not in the folder.</param>
    public void Toggle(string folder, FileWork? file, double from, string key)
    {
        var again = Playing && Key == key;
        Stop();
        if (again || !Allowed()) return;
        Soundtrack sound;
        try
        {
            sound = file == null ? new Soundtrack(folder) : new Soundtrack(file.Source);
            sound.Seek(from);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Failed?.Invoke(file == null ? "Не удалось открыть звук этой записи." : FileText.Silent(file, Soundtrack.Explain(error))!);
            return;
        }
        (Folder, Key, begin, played, stopping, ended, trouble) = (folder, key, from, 0, false, false, null);
        wake = new AutoResetEvent(false);
        thread = new Thread(() => Play(sound, wake)) { IsBackground = true, Name = "player" };
        thread.Start();
        clock.Start();
        Changed?.Invoke();
    }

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
        (thread, wake, Key, Folder) = (null, null, null, null);
        Changed?.Invoke();
        if (trouble != null) Failed?.Invoke(trouble);
    }

    // The thread

    private void Play(Soundtrack sound, AutoResetEvent ready)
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
            var free = new Queue<IntPtr>(headers);
            var queued = new Queue<IntPtr>();
            var more = true;
            while (!stopping && (more || queued.Count > 0))
            {
                while (more && free.Count > 0 && (more = sound.Read(samples) > 0))
                {
                    var header = free.Dequeue();
                    Marshal.Copy(samples, 0, header + size, samples.Length);
                    Check(waveOutWrite(device, header, size));
                    queued.Enqueue(header);
                }
                ready.WaitOne(50);
                while (queued.Count > 0 && (Marshal.PtrToStructure<WaveHeader>(queued.Peek()).Flags & 1) != 0) free.Enqueue(queued.Dequeue());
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
