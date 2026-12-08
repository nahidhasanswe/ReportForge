namespace ReportForge;

/// <summary>A file a rendered report may load.</summary>
public sealed record ReportAsset(string FullPath, string ContentType);

/// <summary>Decides which files in the reports directory a report may load. PDF converters use this.</summary>
public interface IReportAssetProvider
{
    /// <summary>
    /// Finds a stylesheet, script, image or font by its path relative to the reports directory. Returns null
    /// when it is missing, outside the directory, or of a type that is never served (templates, data).
    /// </summary>
    ReportAsset? Find(string relativePath);
}
