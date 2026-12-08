using ReportForge.Security;

namespace ReportForge.Assets;

internal sealed record ReportAsset(string FullPath, string ContentType);

/// <summary>Decides which files in the reports directory may be served to a rendered report.</summary>
internal sealed class ReportAssetProvider(ReportPathResolver paths)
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

    /// <summary>Returns null when the file is missing, outside the directory, or of a type that is not served.</summary>
    public ReportAsset? Find(string relativePath)
    {
        if (!ContentTypes.TryGetValue(Path.GetExtension(relativePath), out var contentType)) return null;
        try
        {
            var fullPath = Path.Combine(paths.Root, paths.Resolve(relativePath));
            return File.Exists(fullPath) ? new ReportAsset(fullPath, contentType) : null;
        }
        catch (ReportPathException)
        {
            return null;
        }
    }
}
