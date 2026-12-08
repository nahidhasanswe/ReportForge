namespace AspNet.Core.ReportForge;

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
    /// <inheritdoc cref="RenderHtmlAsync(string, object?, CancellationToken)" path="/exception"/>
    Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, CancellationToken cancellationToken = default);

    /// <summary>Renders a report to HTML for a tenant, with a watermark or with its assets inlined.</summary>
    /// <inheritdoc cref="RenderHtmlAsync(string, object?, CancellationToken)" path="/exception"/>
    Task<string> RenderHtmlAsync(string reportPath, object? model, RenderOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>Like <see cref="RenderHtmlAsync(string, object?, RenderOptions, CancellationToken)"/>, from JSON.</summary>
    /// <inheritdoc cref="RenderHtmlAsync(string, object?, CancellationToken)" path="/exception"/>
    Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, RenderOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>Renders a report to PDF using a .NET object as its model.</summary>
    /// <inheritdoc cref="RenderHtmlAsync(string, object?, CancellationToken)" path="/exception"/>
    /// <exception cref="ReportPdfException">The PDF could not be produced.</exception>
    Task<byte[]> RenderPdfAsync(string reportPath, object? model = null, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Renders a report to PDF using a JSON document as its model.</summary>
    /// <inheritdoc cref="RenderPdfAsync" path="/exception"/>
    Task<byte[]> RenderPdfFromJsonAsync(string reportPath, string json, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders a report to PDF and writes it to <paramref name="destination"/> without holding the whole
    /// document in memory. Nothing is written unless rendering succeeds. The stream is left open.
    /// </summary>
    /// <inheritdoc cref="RenderPdfAsync" path="/exception"/>
    Task RenderPdfToStreamAsync(string reportPath, Stream destination, object? model = null,
        PdfRenderOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Like <see cref="RenderPdfToStreamAsync"/>, with a JSON document as the model.</summary>
    /// <inheritdoc cref="RenderPdfAsync" path="/exception"/>
    Task RenderPdfFromJsonToStreamAsync(string reportPath, string json, Stream destination,
        PdfRenderOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders several reports and joins them into one PDF, in the order given. The whole result is held in
    /// memory. Page numbers made by Chromium (CSS counters, header and footer) start again in each part.
    /// </summary>
    /// <exception cref="ArgumentException">No parts, or a part has both a model and JSON.</exception>
    /// <inheritdoc cref="RenderPdfAsync" path="/exception"/>
    Task<byte[]> RenderMergedPdfAsync(IReadOnlyList<ReportPart> parts, CancellationToken cancellationToken = default);
}
