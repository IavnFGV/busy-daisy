using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Both tracks of a saved call as one sound, or a file that is stored in the same way.</summary>
internal sealed class Soundtrack : ISound
{
    public const int Rate = 16000;
    private readonly List<(FileStream File, long Start, long? End)> tracks = [];
    private static (FileSource Source, string Path, FileError? Problem)? known;
    private byte[] bytes = [];
    int ISound.Rate => Rate;
    int ISound.Channels => 1;
    void ISound.Open() { } // The files are open since it was made.

    public Soundtrack(string folder)
    {
        try
        {
            foreach (var path in Files(folder))
            {
                var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                tracks.Add((file, 0, null));
                tracks[^1] = (file, FindSound(file).Start, null);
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

    /// <summary>The sound of the call went by the time to keep it: only its length was left.</summary>
    public static bool Removed(string folder) => File.Exists(Path.Combine(folder, "sound.json"));

    public Soundtrack(FileSource? source) : this(source, LocalSource(source)) { }

    private Soundtrack(FileSource? source, string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Verify(source!, file.Length, File.GetLastWriteTimeUtc(file.SafeFileHandle));
            var (start, size) = FindSound(file);
            var available = Math.Min(file.Length - start, size);
            tracks.Add((file, start, start + (available & ~1L)));
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public static FileError? Problem(FileWork work)
    {
        try
        {
            var source = work.Source;
            var path = Locate(source);
            // Other kinds are played by Windows.
            if (!IsWave(path)) return new("format", Speech.Of("Звук в этом формате не поддерживается.", "This sound format is not supported."));
            if (known is { } old && old.Source == source && old.Path == path) return old.Problem;
            FileError? problem = null;
            try { using var sound = new Soundtrack(source, path); }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { problem = Explain(error); }
            known = (source!, path, problem);
            return problem;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        { return Explain(error); }
    }

    internal static FileError Explain(Exception error) => error switch
    {
        SourceException source => source.Problem,
        FileNotFoundException or DirectoryNotFoundException => new("missing", Speech.Of("Исходный файл не найден.", "The original file was not found.")),
        InvalidDataException or EndOfStreamException => new("format", Speech.Of("Звук в этом формате не поддерживается.", "This sound format is not supported.")),
        _ => new("unreadable", Speech.Of("Не удалось открыть исходный файл.", "Could not open the original file.")),
    };

    private static void Verify(FileSource source, long size, DateTime written)
    {
        // Windows FILETIME ticks are 100 ns.
        if (source.Size != size || source.MtimeNs != (written.Ticks - DateTime.UnixEpoch.Ticks) * 100)
            throw new SourceException(new("different_file", Speech.Of("Размер или время изменения отличаются. Укажите исходный файл.", "The size or the time of change differs. Locate the original file.")));
    }

    private static string LocalSource(FileSource? source)
    {
        var path = LocalAny(source);
        if (!IsWave(path)) throw new InvalidDataException();
        return path;
    }

    /// <summary>The local path of a source of any kind, once it is the same file as imported. Throws otherwise.</summary>
    public static string Locate(FileSource? source)
    {
        var path = LocalAny(source);
        var info = new FileInfo(path);
        Verify(source!, info.Length, info.LastWriteTimeUtc);
        return path;
    }

    private static bool IsWave(string path) => Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase);

    private static string LocalAny(FileSource? source)
    {
        if (source?.Error is { } error) throw new SourceException(error);
        if (source?.Path is not { } path || source.Size == null || source.MtimeNs == null)
            throw new SourceException(new("unreadable", Speech.Of("Сведения об исходном файле недоступны.", "Details of the original file are unavailable.")));
        return LocalPath(path, File.GetAttributes, LinkTarget);
    }

    internal static string LocalPath(string path, Func<string, FileAttributes> attributes, Func<string, FileAttributes, string?> linkTarget)
    {
        const FileAttributes away = (FileAttributes)(0x1000 | 0x40000 | 0x400000);
        for (var hop = 0; hop < 64; hop++)
        {
            var root = Path.GetPathRoot(path);
            if (root == null || !Path.IsPathFullyQualified(path) ||
                (OperatingSystem.IsWindows() && (root.Length != 3 || root[1] != ':' || path[2..].Contains(':'))))
                throw new IOException();
            var parts = path[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var current = root;
            var linked = false;
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] is "." or ".." ||
                    OperatingSystem.IsWindows() && (parts[i].EndsWith(' ') || parts[i].EndsWith('.'))) throw new IOException();
                current = Path.Combine(current, parts[i]);
                var flags = attributes(current);
                if ((flags & away) != 0)
                    throw new SourceException(new("offline", Speech.Of("Исходный файл хранится только в облаке.", "The original file is only in the cloud.")));
                if ((flags & FileAttributes.ReparsePoint) == 0) continue;
                if (linkTarget(current, flags) is not { } target) continue;
                if (OperatingSystem.IsWindows() && target.StartsWith(@"\\?\", StringComparison.Ordinal))
                {
                    if (target.Length < 7 || target[5] != ':' || target[6] != '\\') throw new IOException();
                    target = target[4..];
                }
                var parent = Path.GetDirectoryName(current)!;
                path = Path.GetFullPath(Path.Combine([Path.GetFullPath(target, parent), ..parts[(i + 1)..]]));
                linked = true;
                break;
            }
            if (!linked) return current;
        }
        throw new IOException();
    }

    private static string? LinkTarget(string path, FileAttributes attributes)
    {
        if (OperatingSystem.IsWindows())
        {
            var handle = FindFirstFile(@"\\?\" + path, out var data);
            if (handle == new IntPtr(-1)) throw new IOException();
            FindClose(handle);
            if ((data.Tag & 0xFFFF0FFF) == 0x9000001A) return null;
            if (data.Tag is not (0xA000000C or 0xA0000003)) throw new IOException();
        }
        FileSystemInfo entry = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
        return entry.LinkTarget ?? throw new IOException();
    }

    [StructLayout(LayoutKind.Explicit, Size = 592)]
    private struct FindData
    {
        // WIN32_FIND_DATAW.dwReserved0 holds the reparse tag.
        [FieldOffset(36)] public uint Tag;
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindFirstFile(string path, out FindData data);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    private sealed class SourceException(FileError problem) : IOException(problem.Message)
    {
        public FileError Problem { get; } = problem;
    }

    public void Seek(double seconds)
    {
        var offset = (long)(Math.Max(0, seconds) * Rate) * 2;
        foreach (var (file, start, end) in tracks) file.Position = Math.Min(end ?? file.Length, start + offset);
    }

    /// <summary>The next samples, or 0 at the end. A shorter track is silent after its end.</summary>
    public int Read(short[] sound)
    {
        if (bytes.Length != sound.Length * 2) bytes = new byte[sound.Length * 2];
        Array.Clear(sound);
        var longest = 0;
        foreach (var (file, _, end) in tracks)
        {
            var available = end is { } limit ? (int)Math.Clamp(limit - file.Position, 0, bytes.Length) : bytes.Length;
            var count = file.ReadAtLeast(bytes.AsSpan(0, available), available, throwOnEndOfStream: false) / 2;
            for (var i = 0; i < count; i++)
                sound[i] = (short)Math.Clamp(sound[i] + BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2)), short.MinValue, short.MaxValue);
            longest = Math.Max(longest, count);
        }
        return longest;
    }

    private static (long Start, uint Size) FindSound(FileStream file)
    {
        Span<byte> head = stackalloc byte[16];
        file.ReadExactly(head[..12]);
        if (!head[..4].SequenceEqual("RIFF"u8) || !head[8..12].SequenceEqual("WAVE"u8)) throw new InvalidDataException();
        var known = false;
        while (true)
        {
            file.ReadExactly(head[..8]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (head[..4].SequenceEqual("data"u8)) return known ? (file.Position, size) : throw new InvalidDataException();
            var next = file.Position + size + size % 2;
            if (head[..4].SequenceEqual("fmt "u8))
            {
                if (size < head.Length) throw new InvalidDataException();
                file.ReadExactly(head);
                known = BinaryPrimitives.ReadUInt16LittleEndian(head) == 1 && BinaryPrimitives.ReadUInt16LittleEndian(head[2..]) == 1
                        && BinaryPrimitives.ReadUInt32LittleEndian(head[4..]) == Rate && BinaryPrimitives.ReadUInt16LittleEndian(head[14..]) == 16;
            }
            file.Position = next;
        }
    }

    public void Dispose()
    {
        foreach (var (file, _, _) in tracks) file.Dispose();
    }
}
