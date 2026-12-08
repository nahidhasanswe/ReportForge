using Microsoft.Extensions.Options;

namespace ReportForge.Rendering;

/// <summary>Picks a renderer for the HTML and hands it to the PDF converter.</summary>
internal sealed class ReportEngine(
    IEnumerable<IReportRenderer> renderers, IEnumerable<IPdfConverter> converters, IOptions<ReportForgeOptions> settings)
    : IReportEngine
{
    public async Task<string> RenderHtmlAsync(string reportPath, object? model = null, CancellationToken cancellationToken = default) =>
        (await RendererFor(reportPath).RenderAsync(reportPath, model, cancellationToken)).Html;

    public async Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        return (await RendererFor(reportPath).RenderFromJsonAsync(reportPath, json, cancellationToken)).Html;
    }

    public async Task<byte[]> RenderPdfAsync(string reportPath, object? model = null, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var converter = Converter();
        var report = await RendererFor(reportPath).RenderAsync(reportPath, model, cancellationToken);
        return await ConvertAsync(converter, report, options, cancellationToken);
    }

    public async Task<byte[]> RenderPdfFromJsonAsync(string reportPath, string json, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        var converter = Converter();
        var report = await RendererFor(reportPath).RenderFromJsonAsync(reportPath, json, cancellationToken);
        return await ConvertAsync(converter, report, options, cancellationToken);
    }

    private IReportRenderer RendererFor(string reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath)) throw new ReportPathException("A report path is required.");
        return renderers.LastOrDefault(r => r.CanRender(reportPath))
            ?? throw new ReportPathException($"'{reportPath}' is not a kind of report that can be rendered.");
    }

    private IPdfConverter Converter() => converters.LastOrDefault()
        ?? throw new ReportPdfException(
            "No PDF converter is registered. Add the ReportForge.Playwright package and call " +
            "AddReportForge(...).AddPlaywrightPdfConverter().");

    private Task<byte[]> ConvertAsync(
        IPdfConverter converter, RenderedReport report, PdfRenderOptions? options, CancellationToken cancellationToken)
    {
        var html = settings.Value.InjectPrintStyles ? PrintStyles.Inject(report.Html) : report.Html;
        return converter.ConvertAsync(new PdfConversionRequest(html, report.ReportPath, options ?? new()), cancellationToken);
    }
}
