using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace ReportForge.Compilation;

/// <summary>Mounts the reports directory under a virtual prefix so it cannot collide with host views.</summary>
internal sealed class PrefixedFileProvider(string prefix, IFileProvider inner) : IFileProvider
{
    private string? Strip(string path)
    {
        var rooted = "/" + path.TrimStart('~').TrimStart('/');
        return rooted.StartsWith(prefix + "/", StringComparison.Ordinal) ? rooted[prefix.Length..] : null;
    }

    public IFileInfo GetFileInfo(string subpath) =>
        Strip(subpath) is { } path ? inner.GetFileInfo(path) : new NotFoundFileInfo(subpath);

    public IDirectoryContents GetDirectoryContents(string subpath) =>
        Strip(subpath) is { } path ? inner.GetDirectoryContents(path) : NotFoundDirectoryContents.Singleton;

    public IChangeToken Watch(string filter) =>
        Strip(filter) is { } path ? inner.Watch(path.TrimStart('/')) : NullChangeToken.Singleton;
}
