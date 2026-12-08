namespace AspNet.Core.ReportForge.Discovery;

/// <summary>Size and write time; a difference means the file changed.</summary>
internal readonly record struct FileStamp(long Length, DateTime LastWriteUtc);

/// <summary>Walks the reports directory. Shared by the catalog and the watcher so they agree on what exists.</summary>
internal static class ReportDirectory
{
    /// <summary>
    /// All files by relative path. Skips hidden entries and does not descend into linked folders,
    /// which could loop or lead outside the directory.
    /// </summary>
    public static Dictionary<string, FileStamp> Scan(string root)
    {
        var files = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        var pending = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
        while (pending.TryPop(out var directory))
        {
            try
            {
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry.Name.StartsWith('.')) continue;
                    if (entry is DirectoryInfo folder)
                    {
                        if (folder.LinkTarget is null) pending.Push(folder);
                    }
                    else if (Stamp((FileInfo)entry) is { } stamp)
                    {
                        files[Path.GetRelativePath(root, entry.FullName).Replace(Path.DirectorySeparatorChar, '/')] = stamp;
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
