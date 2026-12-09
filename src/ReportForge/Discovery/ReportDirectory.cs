namespace AspNet.Core.ReportForge.Discovery;

/// <summary>Size and write time; a difference means the file changed.</summary>
internal readonly record struct FileStamp(long Length, DateTime LastWriteUtc);

/// <summary>Walks the reports directory. Shared by the catalog and the watcher so they agree on what exists.</summary>
internal static class ReportDirectory
{
    /// <summary>
    /// All files by relative path. Skips hidden entries. Linked folders could loop or lead outside the directory,
    /// so they are entered only when <paramref name="follow"/> accepts them, never one already entered on the way or
    /// holding the link itself, and only a few deep.
    /// </summary>
    public static Dictionary<string, FileStamp> Scan(string root, Func<string, bool>? follow = null)
    {
        var files = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        // Each folder, with the targets of the links taken to reach it.
        var pending = new Stack<(DirectoryInfo Folder, string[] Links)>([(new DirectoryInfo(root), [])]);
        while (pending.TryPop(out var next))
        {
            var (directory, links) = next;
            try
            {
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry.Name.StartsWith('.')) continue;
                    if (entry is DirectoryInfo folder)
                    {
                        if (folder.LinkTarget is null) pending.Push((folder, links));
                        else if (follow?.Invoke(Relative(root, folder)) == true && Target(folder, links) is { } target)
                            pending.Push((folder, [.. links, target]));
                    }
                    else if (Stamp((FileInfo)entry) is { } stamp)
                    {
                        files[Relative(root, entry)] = stamp;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Removed or locked while being read; the next scan sees the result.
            }
        }
        return files;
    }

    private const int MaxLinks = 8;

    /// <summary>Where a link leads, or null if entering it would go round in circles.</summary>
    private static string? Target(DirectoryInfo link, string[] taken)
    {
        if (taken.Length >= MaxLinks || link.ResolveLinkTarget(returnFinalTarget: true) is not { } resolved) return null;
        var target = Path.TrimEndingDirectorySeparator(resolved.FullName);
        var holdsTheLink = link.FullName.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        return holdsTheLink || taken.Contains(target, StringComparer.Ordinal) ? null : target;
    }

    private static string Relative(string root, FileSystemInfo entry) =>
        Path.GetRelativePath(root, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');

    private static FileStamp? Stamp(FileInfo file)
    {
        try
        {
            if (file.LinkTarget is not null)
            {
                if (file.ResolveLinkTarget(returnFinalTarget: true) is not FileInfo target) return null;
                file = target;
            }
            return file.Exists ? new FileStamp(file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
