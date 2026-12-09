using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace AspNet.Core.ReportForge.Discovery;

/// <summary>Size and write time; a difference means the file changed.</summary>
internal readonly record struct FileStamp(long Length, DateTime LastWriteUtc);

/// <summary>Walks the reports directory. Shared by the catalog and the watcher so they agree on what exists.</summary>
internal static class ReportDirectory
{
    /// <summary>
    /// All files by relative path. Skips hidden entries. Linked folders could loop or lead outside the directory,
    /// so they are entered only when <paramref name="follow"/> accepts them, never one already entered on the way or
    /// holding the link itself, only a few deep and only so many in all: so many different targets, and so many
    /// entries however few targets there are. Reaching a limit leaves files out, so it is logged (once per
    /// directory and limit) when a <paramref name="log"/> is given.
    /// </summary>
    public static Dictionary<string, FileStamp> Scan(
        string root, Func<string, bool>? follow = null, ILogger? log = null)
    {
        var files = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        var entered = 0;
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
                        else if (follow?.Invoke(Relative(root, folder)) == true)
                        {
                            if (links.Length >= MaxLinks) Warn(log, root, "depth", $"links more than {MaxLinks} deep");
                            else if (Target(folder, links) is { } target)
                            {
                                // Many links to one place are one target, but each is still a way in, up to a hard limit.
                                var isNew = !targets.Contains(target);
                                if ((isNew && targets.Count >= MaxFollowed) || entered >= MaxEntered)
                                    Warn(log, root, isNew ? "targets" : "entries",
                                        isNew ? $"more than {MaxFollowed} different linked folders"
                                              : $"more than {MaxEntered} links");
                                else
                                {
                                    targets.Add(target);
                                    entered++;
                                    pending.Push((folder, [.. links, target]));
                                }
                            }
                        }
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

    // Links lead many ways, so what is followed is limited: how many in a row, and how many in all.
    private const int MaxLinks = 4;
    private const int MaxFollowed = 200;
    private const int MaxEntered = 2000;

    private static readonly ConcurrentDictionary<string, bool> Warned = new(StringComparer.Ordinal);

    private static void Warn(ILogger? log, string root, string limit, string what)
    {
        if (log is null || !Warned.TryAdd($"{root}\n{limit}", true)) return;
        log.LogWarning(
            "The reports directory {Root} has {What}. Linked folders beyond that are not scanned, so their reports " +
            "are not watched and changes in them are not noticed. Replace some links with real folders.", root, what);
    }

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
