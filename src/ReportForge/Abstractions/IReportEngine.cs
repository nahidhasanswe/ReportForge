namespace ReportForge;

/// <summary>Renders report templates found in the reports directory.</summary>
public interface IReportEngine
{
    /// <summary>Renders a report to HTML using a .NET object as its model.</summary>
    /// <param name="reportPath">Path relative to the reports directory, for example <c>Invoice/Invoice.cshtml</c>.</param>
    /// <param name="model">For a template with <c>@model T</c>, an instance of <c>T</c>; otherwise any object.</param>
    /// <param name="cancellationToken">Cancels the render between its steps.</param>
    /// <exception cref="ReportPathException">The path is not a template inside the reports directory.</exception>
    /// <exception cref="ReportNotFoundException">The template does not exist.</exception>
    /// <exception cref="ReportCompilationException">The template, its layout or a partial does not compile.</exception>
    /// <exception cref="ReportModelException">The model does not fit the template.</exception>
    Task<string> RenderHtmlAsync(string reportPath, object? model = null, CancellationToken cancellationToken = default);

    /// <summary>Renders a report to HTML using a JSON document as its model.</summary>
    /// <inheritdoc cref="RenderHtmlAsync" path="/exception"/>
    Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, CancellationToken cancellationToken = default);

    /// <summary>Renders a report to PDF using a .NET object as its model.</summary>
    /// <inheritdoc cref="RenderHtmlAsync" path="/exception"/>
    /// <exception cref="ReportPdfException">The PDF could not be produced.</exception>
    Task<byte[]> RenderPdfAsync(string reportPath, object? model = null, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Renders a report to PDF using a JSON document as its model.</summary>
    /// <inheritdoc cref="RenderPdfAsync" path="/exception"/>
    Task<byte[]> RenderPdfFromJsonAsync(string reportPath, string json, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default);
}
