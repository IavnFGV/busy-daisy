using System.Buffers.Binary;
using System.IO;

namespace HandySteno.Overlay;

/// <summary>Both tracks of a saved call as one sound.</summary>
internal sealed class Soundtrack : IDisposable
{
    public const int Rate = 16000;
    private readonly List<(FileStream File, long Start)> tracks = [];
    private byte[] bytes = [];

    public Soundtrack(string folder)
    {
        try
        {
            foreach (var path in Files(folder))
            {
                var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                tracks.Add((file, 0));
                tracks[^1] = (file, FindSound(file));
            }
            if (tracks.Count == 0) throw new FileNotFoundException();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static IEnumerable<string> Files(string folder) =>
        new[] { "mic.wav", "system.wav" }.Select(name => Path.Combine(folder, name)).Where(File.Exists);

    public void Seek(double seconds)
    {
        var offset = (long)(Math.Max(0, seconds) * Rate) * 2;
        foreach (var (file, start) in tracks) file.Position = Math.Min(file.Length, start + offset);
    }

    /// <summary>The next samples, or 0 at the end. A shorter track is silent after its end.</summary>
    public int Read(short[] sound)
    {
        if (bytes.Length != sound.Length * 2) bytes = new byte[sound.Length * 2];
        Array.Clear(sound);
        var longest = 0;
        foreach (var (file, _) in tracks)
        {
            var count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) / 2;
            for (var i = 0; i < count; i++)
                sound[i] = (short)Math.Clamp(sound[i] + BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2)), short.MinValue, short.MaxValue);
            longest = Math.Max(longest, count);
        }
        return longest;
    }

    /// <summary>Skips the header. Its length of the sound is not used: after a crash it may be wrong.</summary>
    private static long FindSound(FileStream file)
    {
        Span<byte> head = stackalloc byte[16];
        file.ReadExactly(head[..12]);
        if (!head[..4].SequenceEqual("RIFF"u8) || !head[8..12].SequenceEqual("WAVE"u8)) throw new InvalidDataException();
        var known = false;
        while (true)
        {
            file.ReadExactly(head[..8]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (head[..4].SequenceEqual("data"u8)) return known ? file.Position : throw new InvalidDataException();
            var next = file.Position + size + size % 2;
            if (head[..4].SequenceEqual("fmt "u8))
            {
                file.ReadExactly(head);
                known = BinaryPrimitives.ReadUInt16LittleEndian(head) == 1 && BinaryPrimitives.ReadUInt16LittleEndian(head[2..]) == 1
                        && BinaryPrimitives.ReadUInt32LittleEndian(head[4..]) == Rate && BinaryPrimitives.ReadUInt16LittleEndian(head[14..]) == 16;
            }
            file.Position = next;
        }
    }

    public void Dispose()
    {
        foreach (var (file, _) in tracks) file.Dispose();
    }
}
