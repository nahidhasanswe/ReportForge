namespace AspNet.Core.ReportForge;

/// <summary>A report: a template in the reports directory, or a registered component. Paths use '/'.</summary>
/// <param name="RelativePath">Path to pass to <see cref="IReportEngine"/>.</param>
/// <param name="DisplayName">File name without extension.</param>
/// <param name="Layout">
/// The layout written in the template, for information only. Layouts set by <c>_ViewStart</c> or chosen
/// by code are not detected.
/// </param>
/// <param name="SampleJsonPath">The <c>{name}.sample.json</c> file for this path in the reports directory, if present.</param>
public sealed record ReportDescriptor(string RelativePath, string DisplayName, string? Layout, string? SampleJsonPath)
{
    /// <summary>What the report renders to: <see cref="ReportFormat.Html"/> (which can also be made into a PDF) or <see cref="ReportFormat.Excel"/>.</summary>
    public ReportFormat Format { get; init; } = ReportFormat.Html;
}

/// <summary>Files that changed since the previous notification. A rename is a deletion plus an addition.</summary>
public sealed record ReportChangeSet(
    IReadOnlyList<string> Added, IReadOnlyList<string> Modified, IReadOnlyList<string> Deleted);

/// <summary>Lists the reports and tells when files in the reports directory change.</summary>
public interface IReportCatalog
{
    /// <summary>
    /// Registered component reports and the templates on disk now, ordered by path. Files and folders starting
    /// with '_' (layouts, partials) or '.' are not reports.
    /// </summary>
    IReadOnlyList<ReportDescriptor> GetReports();

    /// <summary>
    /// Yields a change set whenever templates, JSON or assets change, until cancelled. By the time a change
    /// is reported, rendering uses the new files.
    /// </summary>
    IAsyncEnumerable<ReportChangeSet> WatchAsync(CancellationToken cancellationToken = default);
}
