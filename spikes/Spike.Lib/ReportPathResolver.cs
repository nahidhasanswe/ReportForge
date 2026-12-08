namespace Spike.Lib;

public static class ReportPathResolver
{
    /// <summary>Returns the full path, or null when it falls outside the root (symlinks not yet handled).</summary>
    public static string? Resolve(string root, string requested)
    {
        var full = Path.GetFullPath(Path.Combine(root, requested));
        var rel = Path.GetRelativePath(root, full);
        var outside = rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar) || Path.IsPathRooted(rel);
        return outside ? null : full;
    }
}
