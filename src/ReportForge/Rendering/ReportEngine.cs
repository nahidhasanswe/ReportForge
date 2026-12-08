using Microsoft.Extensions.Options;
using UglyToad.PdfPig.Writer;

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

    public async Task RenderPdfToStreamAsync(string reportPath, Stream destination, object? model = null,
        PdfRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ThrowIfNotWritable(destination);
        var converter = Converter();
        var report = await RendererFor(reportPath).RenderAsync(reportPath, model, cancellationToken);
        await converter.ConvertToStreamAsync(Request(report, options), destination, cancellationToken);
    }

    public async Task RenderPdfFromJsonToStreamAsync(string reportPath, string json, Stream destination,
        PdfRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        ThrowIfNotWritable(destination);
        var converter = Converter();
        var report = await RendererFor(reportPath).RenderFromJsonAsync(reportPath, json, cancellationToken);
        await converter.ConvertToStreamAsync(Request(report, options), destination, cancellationToken);
    }

    public async Task<byte[]> RenderMergedPdfAsync(IReadOnlyList<ReportPart> parts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0) throw new ArgumentException("There is nothing to merge.", nameof(parts));
        if (parts.Any(p => p is null || (p.Model is not null && p.Json is not null)))
            throw new ArgumentException("Each part needs a report path and at most one of Model and Json.", nameof(parts));

        var converter = Converter();

        // All templates first, so that a bad part fails before any time is spent printing.
        var requests = new List<PdfConversionRequest>(parts.Count);
        foreach (var part in parts)
        {
            var renderer = RendererFor(part.ReportPath);
            var report = part.Json is { } json
                ? await renderer.RenderFromJsonAsync(part.ReportPath, json, cancellationToken)
                : await renderer.RenderAsync(part.ReportPath, part.Model, cancellationToken);
            requests.Add(Request(report, part.Options));
        }

        // One at a time, so that a large batch does not take every render slot from other callers.
        var documents = new List<byte[]>(requests.Count);
        foreach (var request in requests)
            documents.Add(await converter.ConvertAsync(request, cancellationToken));

        if (documents.Count == 1) return documents[0];
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return PdfMerger.Merge(documents);
        }
        catch (Exception ex)
        {
            throw new ReportPdfException($"The {documents.Count} documents could not be merged: {ex.Message}", ex);
        }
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

    private static void ThrowIfNotWritable(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The stream cannot be written to.", nameof(destination));
    }

    private PdfConversionRequest Request(RenderedReport report, PdfRenderOptions? options)
    {
        var html = settings.Value.InjectPrintStyles ? PrintStyles.Inject(report.Html) : report.Html;
        return new PdfConversionRequest(html, report.ReportPath, options ?? new());
    }

    private Task<byte[]> ConvertAsync(
        IPdfConverter converter, RenderedReport report, PdfRenderOptions? options, CancellationToken cancellationToken) =>
        converter.ConvertAsync(Request(report, options), cancellationToken);
}
