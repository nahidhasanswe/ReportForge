namespace AspNet.Core.ReportForge.Security;

/// <summary>Maps a caller-supplied relative path to a file that is really inside the reports directory.</summary>
internal sealed class ReportPathResolver
{
    private const int MaxLinkDepth = 32;

    public ReportPathResolver(string root) => Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public string Root { get; }

    /// <summary>As <see cref="Resolve(string)"/>, and also requires the given extension.</summary>
    public string Resolve(string requested, string requiredSuffix)
    {
        var relative = Resolve(requested);
        return relative.EndsWith(requiredSuffix, StringComparison.OrdinalIgnoreCase)
            ? relative
            : throw new ReportPathException($"'{requested}' must end with '{requiredSuffix}'.");
    }

    /// <summary>
    /// Resolves a template for a tenant: <c>Path</c> is the one asked for, <c>File</c> the one to compile,
    /// which is the tenant's replacement if there is one. Tenant folders cannot be asked for directly.
    /// </summary>
    public (string Path, string File) ResolveTemplate(string requested, string requiredSuffix, string? tenant)
    {
        var path = Resolve(requested, requiredSuffix);
        if (Tenants.Contains(path))
            throw new ReportPathException($"'{requested}' is in the tenant folder. Name the report and set the tenant instead.");

        if (Tenants.Validate(tenant) is { } key)
        {
            var replacement = Resolve(Tenants.PathFor(key, path));
            if (System.IO.File.Exists(System.IO.Path.Combine(Root, replacement))) return (path, replacement);
        }
        return (path, path);
    }

    /// <summary>
    /// Returns the normalised path relative to the root, using '/' separators.
    /// Rejects rooted paths, traversal and symlinks leading outside the root.
    /// </summary>
    public string Resolve(string requested)
    {
        if (string.IsNullOrWhiteSpace(requested) || requested.Contains('\0'))
            throw new ReportPathException("A report path is required.");

        var normalised = requested.Replace('\\', '/');
        if (normalised.StartsWith('/') || normalised.StartsWith('~') || Path.IsPathRooted(normalised) || normalised.Contains(':'))
            throw new ReportPathException($"'{requested}' must be relative to the reports directory.");

        var full = Path.GetFullPath(Path.Combine(Root, normalised));
        if (!IsInside(Root, full) || !IsInside(RealPath(Root), RealPath(full)))
            throw new ReportPathException($"'{requested}' is outside the reports directory.");

        return Path.GetRelativePath(Root, full).Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>
    /// A resolved path spelled as the entries on disk are, or null if there is nothing there. Where letter case is
    /// ignored, every spelling would otherwise be compiled and kept separately.
    /// </summary>
    public string? AsOnDisk(string relative)
    {
        var parts = relative.Split('/');
        var current = Root;
        for (var i = 0; i < parts.Length; i++)
        {
            string? other = null, exact = null;
            if (NamesIn(current) is not { } names) return null;
            foreach (var name in names)
            {
                if (name == parts[i]) { exact = name; break; }
                if (SameName(name, parts[i])) other = name;
            }
            // Another spelling counts only where the file system itself takes it for the same entry.
            if ((exact ?? (Path.Exists(Path.Combine(current, parts[i])) ? other : null)) is not { } found) return null;
            parts[i] = found;
            current = Path.Combine(current, found);
        }
        return string.Join('/', parts);
    }

    // A folder's entries, kept until the folder changes: a report may ask for hundreds of images from one folder.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Changed, string[] Names)> _listings = new();

    private const int MaxListings = 1024;

    internal int CachedListings => _listings.Count;

    private string[]? NamesIn(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                // Never trust what was kept for a folder that is not there, and do not keep it.
                _listings.TryRemove(folder, out _);
                return null;
            }
            var changed = Directory.GetLastWriteTimeUtc(folder);
            if (_listings.TryGetValue(folder, out var known) && known.Changed == changed) return known.Names;
            var names = Directory.EnumerateFileSystemEntries(folder).Select(e => Path.GetFileName(e)).ToArray();
            ForgetMissingBelow(folder, names);
            // A change within the same instant as the listing may be missed, so only older listings are kept.
            if (DateTime.UtcNow - changed > TimeSpan.FromSeconds(2))
            {
                // Names can come from requests, so what is kept must not grow with them.
                if (_listings.Count >= MaxListings) _listings.Clear();
                _listings[folder] = (changed, names);
            }
            return names;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // as File.Exists would say: nothing there
        }
    }

    // A folder that is no longer listed in its parent is gone, with everything below it.
    private void ForgetMissingBelow(string folder, string[] names)
    {
        if (_listings.IsEmpty) return;
        var below = folder + Path.DirectorySeparatorChar;
        foreach (var key in _listings.Keys)
        {
            if (!key.StartsWith(below, StringComparison.Ordinal)) continue;
            var first = key[below.Length..].Split(Path.DirectorySeparatorChar, 2)[0];
            if (!names.Contains(first, StringComparer.Ordinal)) _listings.TryRemove(key, out _);
        }
    }

    // Ignoring letter case, and whether accented letters are written as one character or two (macOS takes both).
    private static bool SameName(string name, string requested)
    {
        if (name.Equals(requested, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            return name.Normalize().Equals(requested.Normalize(), StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false; // not well formed text
        }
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
