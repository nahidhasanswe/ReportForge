namespace AspNet.Core.ReportForge;

/// <summary>HTML produced by a renderer.</summary>
/// <param name="Html">The document.</param>
/// <param name="ReportPath">
/// The report's normalised path, using '/'. Relative asset URLs in the HTML start from its folder.
/// </param>
public sealed record RenderedReport(string Html, string ReportPath);

/// <summary>
/// Turns one kind of report into HTML. The engine uses the last registered renderer that accepts a path.
/// </summary>
public interface IReportRenderer
{
    /// <summary>Whether this renderer handles the report. Must not access the file system.</summary>
    bool CanRender(string reportPath);

    /// <summary>Renders with a .NET object as the model.</summary>
    /// <remarks>
    /// Only <see cref="RenderOptions.Tenant"/> concerns a renderer; the engine applies watermarks and inlining.
    /// <see cref="RenderedReport.ReportPath"/> is the path asked for, not that of a tenant's replacement.
    /// </remarks>
    Task<RenderedReport> RenderAsync(string reportPath, object? model, RenderOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>Renders with a JSON document as the model.</summary>
    Task<RenderedReport> RenderFromJsonAsync(string reportPath, string json, RenderOptions options,
        CancellationToken cancellationToken = default);
}
