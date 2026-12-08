namespace ReportForge.Security;

/// <summary>Maps a caller-supplied relative path to a file that is really inside the reports directory.</summary>
internal sealed class ReportPathResolver
{
    private const int MaxLinkDepth = 32;

    public ReportPathResolver(string root) => Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public string Root { get; }

    /// <summary>
    /// Returns the normalised path relative to the root, using '/' separators.
    /// Rejects rooted paths, traversal, symlinks leading outside the root, and unexpected extensions.
    /// </summary>
    public string Resolve(string requested, string requiredSuffix)
    {
        if (string.IsNullOrWhiteSpace(requested) || requested.Contains('\0'))
            throw new ReportPathException("A report path is required.");

        var normalised = requested.Replace('\\', '/');
        if (normalised.StartsWith('/') || normalised.StartsWith('~') || Path.IsPathRooted(normalised) || normalised.Contains(':'))
            throw new ReportPathException($"'{requested}' must be relative to the reports directory.");

        var full = Path.GetFullPath(Path.Combine(Root, normalised));
        if (!IsInside(Root, full) || !IsInside(RealPath(Root), RealPath(full)))
            throw new ReportPathException($"'{requested}' is outside the reports directory.");

        if (!full.EndsWith(requiredSuffix, StringComparison.OrdinalIgnoreCase))
            throw new ReportPathException($"'{requested}' must end with '{requiredSuffix}'.");

        return Path.GetRelativePath(Root, full).Replace(Path.DirectorySeparatorChar, '/');
    }

    private static bool IsInside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != "." && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    /// <summary>Follows every symlink along the path, including links in parent folders.</summary>
    private static string RealPath(string path, int depth = 0)
    {
        if (depth > MaxLinkDepth) throw new ReportPathException("Too many levels of symbolic links.");

        var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is { } target)
                current = RealPath(Path.GetFullPath(target, Path.GetDirectoryName(current)!), depth + 1);
        }
        return current;
    }
}
