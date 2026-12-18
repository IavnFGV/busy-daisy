using System.IO;

namespace HandySteno.Overlay;

/// <summary>What has been dropped or chosen, sorted out before the core sees it.</summary>
/// <param name="Taken">Paths for the core.</param>
/// <param name="Refused">Names to tell about: files dropped by hand that do not fit, folders that cannot be read.</param>
/// <param name="Problem">Why nothing has been taken.</param>
/// <param name="Folder">Name of the only dropped folder, a ready title for a project.</param>
/// <param name="Skipped">Files inside folders that are not recordings: only counted, there may be hundreds.</param>
internal sealed record FileChoice(IReadOnlyList<string> Taken, IReadOnlyList<string> Refused, string? Problem = null,
    string? Folder = null, int Skipped = 0);

/// <summary>Everything inside a folder and its subfolders, by names and attributes only.</summary>
internal sealed record FolderContents(IReadOnlyList<string> Files, IReadOnlyList<string> Unread)
{
    /// <summary>A whole disk dropped by mistake must not be walked for minutes.</summary>
    internal const int Limit = 20_000;
    // Listing such a folder would ask OneDrive for its contents.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000;

    public bool TooMany => Files.Count > Limit;

    public static FolderContents Read(string root)
    {
        var (files, unread) = (new List<string>(), new List<string>());
        var ahead = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
        while (ahead.TryPop(out var folder) && files.Count <= Limit)
        {
            try
            {
                if (folder.Attributes.HasFlag(RecallOnOpen)) throw new IOException();
                foreach (var entry in folder.EnumerateFileSystemInfos())
                {
                    // A link may lead back here. OneDrive folders are reparse points too, but have no target.
                    if (entry is not DirectoryInfo inner) files.Add(entry.FullName);
                    else if (inner.LinkTarget == null) ahead.Push(inner);
                    else unread.Add(inner.Name);
                    if (files.Count > Limit) break;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                unread.Add(folder.Name);
            }
        }
        return new(files, unread);
    }
}
