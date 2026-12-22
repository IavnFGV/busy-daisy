using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HandySteno.Client;

namespace HandySteno.Overlay;

/// <summary>Ready JPEG frames decoded off the window thread and kept in a small cache.</summary>
internal sealed class FrameCache
{
    private const int Capacity = 24;
    private const int DecodeWidth = 240;
    private const long RetryMs = 4000;
    private const long MaxBytes = 16 * 1024 * 1024;
    private const FileAttributes Cloud = FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000;
    private readonly object gate = new();
    private readonly Dictionary<string, Slot> slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> order = [];

    internal static FrameCache Shared { get; } = new();

    private sealed class Slot(string key, Task<ImageSource?> task, LinkedListNode<string> node, long started)
    {
        public string Key { get; } = key;
        public Task<ImageSource?> Task { get; } = task;
        public LinkedListNode<string> Node { get; } = node;
        public long Started { get; } = started;
    }

    /// <summary>Cached picture, or starts decoding it in the background. Never throws for a bad file.</summary>
    internal Task<ImageSource?> Load(string? folder, RecordingFrame? frame)
    {
        if (frame == null || string.IsNullOrWhiteSpace(frame.File)) return Task.FromResult<ImageSource?>(null);
        var key = (folder ?? "") + "\n" + frame.File;
        lock (gate)
        {
            if (slots.TryGetValue(key, out var slot))
            {
                var failed = slot.Task.IsFaulted ||
                    slot.Task.IsCompletedSuccessfully && slot.Task.Result == null && Environment.TickCount64 - slot.Started >= RetryMs;
                if (!failed)
                {
                    Touch(slot);
                    return slot.Task;
                }
                Remove(slot);
            }
            var task = Task.Run(() => Decode(folder, frame.File));
            var node = order.AddFirst(key);
            slot = new Slot(key, task, node, Environment.TickCount64);
            slots[key] = slot;
            while (slots.Count > Capacity && order.Last is { } last)
            {
                order.RemoveLast();
                if (slots.TryGetValue(last.Value, out var old) && ReferenceEquals(old.Node, last)) slots.Remove(last.Value);
            }
            return task;
        }
    }

    private void Touch(Slot slot)
    {
        if (order.First == slot.Node) return;
        order.Remove(slot.Node);
        order.AddFirst(slot.Node);
    }

    private void Remove(Slot slot)
    {
        order.Remove(slot.Node);
        if (slots.TryGetValue(slot.Key, out var current) && ReferenceEquals(current, slot)) slots.Remove(slot.Key);
    }

    private static ImageSource? Decode(string? folder, string relative)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return null;
            var extension = Path.GetExtension(relative);
            if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                return null;
            var root = Path.GetFullPath(folder);
            var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | Cloud)) != 0) return null;
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length <= 0 || stream.Length > MaxBytes) return null;
                bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
            }
            using var memory = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = memory;
            image.DecodePixelWidth = DecodeWidth;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.EndInit();
            image.Freeze();
            return image;
        }
        // A bad file must never break the player or fault the shared task.
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }
}
