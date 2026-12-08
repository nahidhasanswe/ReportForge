using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Spike.Lib;

/// <summary>Mounts the reports folder under a virtual prefix so it cannot collide with host views.</summary>
internal sealed class PrefixedFileProvider(string prefix, PhysicalFileProvider inner) : IFileProvider
{
    private string? Strip(string path)
    {
        var p = "/" + path.TrimStart('~').TrimStart('/');
        return p.StartsWith(prefix + "/", StringComparison.Ordinal) ? p[prefix.Length..] : null;
    }

    public IFileInfo GetFileInfo(string subpath) =>
        Strip(subpath) is { } s ? inner.GetFileInfo(s) : new NotFoundFileInfo(subpath);

    public IDirectoryContents GetDirectoryContents(string subpath) =>
        Strip(subpath) is { } s ? inner.GetDirectoryContents(s) : NotFoundDirectoryContents.Singleton;

    public IChangeToken Watch(string filter) =>
        Strip(filter) is { } s ? inner.Watch(s.TrimStart('/')) : NullChangeToken.Singleton;
}
