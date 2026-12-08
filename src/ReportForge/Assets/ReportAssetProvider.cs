using AspNet.Core.ReportForge.Security;

namespace AspNet.Core.ReportForge.Assets;

internal sealed class ReportAssetProvider(ReportPathResolver paths) : IReportAssetProvider
{
    // Templates and sample data are deliberately absent.
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".svg"] = "image/svg+xml",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
    };

    /// <summary>Whether files with this name's extension are ever handed to a report.</summary>
    public static bool Serves(string path) => ContentTypes.ContainsKey(Path.GetExtension(path));

    public ReportAsset? Find(string relativePath, string? tenant = null)
    {
        if (!ContentTypes.TryGetValue(Path.GetExtension(relativePath), out var contentType)) return null;
        try
        {
            var path = paths.Resolve(relativePath);
            // A tenant folder is reachable only through its own tenant, never by naming it.
            if (Tenants.Contains(path)) return null;

            if (Tenants.Validate(tenant) is { } key && Existing(paths.Resolve(Tenants.PathFor(key, path))) is { } own)
                return new ReportAsset(own, contentType);
            return Existing(path) is { } shared ? new ReportAsset(shared, contentType) : null;
        }
        catch (ReportPathException)
        {
            return null;
        }
    }

    private string? Existing(string path)
    {
        var fullPath = Path.Combine(paths.Root, path);
        return File.Exists(fullPath) ? fullPath : null;
    }
}
