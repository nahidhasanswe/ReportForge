using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Compilation;

/// <summary>
/// Mounts the reports directory under a virtual prefix so it cannot collide with host views.
/// Change tokens come from the report watcher, so recompilation and change notifications agree.
/// </summary>
/// <remarks>
/// A template that replaces a shared one for a tenant lives in <c>_Tenants/{key}/{folder}/</c>, and Razor looks for
/// <c>_ViewImports</c> and <c>_ViewStart</c> in the folders above the template, which are not those of the shared
/// template. So where the tenant folder has none of its own, the shared folder's file appears there.
/// </remarks>
/// <param name="prefix">The virtual folder the reports are mounted at.</param>
/// <param name="inner">The reports directory.</param>
/// <param name="watch">Creates a change token for a path relative to the reports directory.</param>
/// <param name="hostPrefix">
/// Where the reports directory is below the application's content root, as a path starting with '/', or null.
/// Razor looks for <c>_ViewStart</c> files there, because it names a view by its place on disk.
/// </param>
internal sealed class PrefixedFileProvider(
    string prefix, IFileProvider inner, Func<string, IChangeToken> watch, string? hostPrefix = null) : IFileProvider
{
    private static readonly string[] Inherited = ["_ViewImports.cshtml", "_ViewStart.cshtml"];

    private string? Strip(string path)
    {
        var rooted = "/" + path.TrimStart('~').TrimStart('/');
        return rooted.StartsWith(prefix + "/", StringComparison.Ordinal) ? rooted[prefix.Length..] : null;
    }

    // Only for the files a tenant folder inherits: the rest of the host's folders are not ours to answer for.
    private string? StripHost(string path)
    {
        if (hostPrefix is null) return null;
        var rooted = "/" + path.TrimStart('~').TrimStart('/');
        return rooted.StartsWith(hostPrefix + "/", StringComparison.Ordinal) ? rooted[hostPrefix.Length..] : null;
    }

    /// <summary>The shared file standing in for <c>/_Tenants/{key}/{folder}/_ViewImports.cshtml</c>, or null.</summary>
    private static string? SharedCounterpart(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // _Tenants, key, at least one folder, file name. The tenant's own top folder is covered by the root files.
        if (parts.Length < 4 || !parts[0].Equals(Tenants.Folder, StringComparison.OrdinalIgnoreCase)
            || !Inherited.Contains(parts[^1], StringComparer.OrdinalIgnoreCase))
            return null;
        return "/" + string.Join('/', parts[2..]);
    }

    public IFileInfo GetFileInfo(string subpath)
    {
        if (Strip(subpath) is { } path)
        {
            var own = inner.GetFileInfo(path);
            return !own.Exists && SharedCounterpart(path) is { } shared ? inner.GetFileInfo(shared) : own;
        }
        if (StripHost(subpath) is { } hosted && SharedCounterpart(hosted) is { } counterpart
            && !inner.GetFileInfo(hosted).Exists)
            return inner.GetFileInfo(counterpart);
        return new NotFoundFileInfo(subpath);
    }

    public IDirectoryContents GetDirectoryContents(string subpath) =>
        Strip(subpath) is { } path ? inner.GetDirectoryContents(path) : NotFoundDirectoryContents.Singleton;

    public IChangeToken Watch(string filter)
    {
        if (Strip(filter) is { } path)
            return SharedCounterpart(path) is { } shared ? new CompositeChangeToken([watch(path), watch(shared)]) : watch(path);
        return StripHost(filter) is { } hosted && SharedCounterpart(hosted) is { } counterpart
            ? watch(counterpart)
            : NullChangeToken.Singleton;
    }
}
