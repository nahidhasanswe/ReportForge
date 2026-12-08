using Microsoft.Extensions.Options;
using AspNet.Core.ReportForge.Assets;
using AspNet.Core.ReportForge.Security;
using UglyToad.PdfPig.Writer;

namespace AspNet.Core.ReportForge.Rendering;

/// <summary>Picks a renderer for the HTML and hands it to the PDF converter.</summary>
internal sealed class ReportEngine(
    IEnumerable<IReportRenderer> renderers, IEnumerable<IPdfConverter> converters, IOptions<ReportForgeOptions> settings,
    AssetInliner inliner)
    : IReportEngine
{
    private static readonly RenderOptions Defaults = new();

    public Task<string> RenderHtmlAsync(string reportPath, object? model = null, CancellationToken cancellationToken = default) =>
        RenderHtmlAsync(reportPath, model, Defaults, cancellationToken);

    public Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, CancellationToken cancellationToken = default) =>
        RenderHtmlFromJsonAsync(reportPath, json, Defaults, cancellationToken);

    public async Task<string> RenderHtmlAsync(string reportPath, object? model, RenderOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var report = await RenderModelAsync(reportPath, model, options, cancellationToken);
        return Decorate(report, options);
    }

    public async Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, RenderOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(options);
        var report = await RenderJsonAsync(reportPath, json, options, cancellationToken);
        return Decorate(report, options);
    }

    public async Task<byte[]> RenderPdfAsync(string reportPath, object? model = null, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var converter = Converter();
        var report = await RenderModelAsync(reportPath, model, options, cancellationToken);
        return await ConvertAsync(converter, report, options, cancellationToken);
    }

    public async Task<byte[]> RenderPdfFromJsonAsync(string reportPath, string json, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        var converter = Converter();
        var report = await RenderJsonAsync(reportPath, json, options, cancellationToken);
        return await ConvertAsync(converter, report, options, cancellationToken);
    }

    public async Task RenderPdfToStreamAsync(string reportPath, Stream destination, object? model = null,
        PdfRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ThrowIfNotWritable(destination);
        var converter = Converter();
        var report = await RenderModelAsync(reportPath, model, options, cancellationToken);
        await converter.ConvertToStreamAsync(Request(report, options), destination, cancellationToken);
    }

    public async Task RenderPdfFromJsonToStreamAsync(string reportPath, string json, Stream destination,
        PdfRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        ThrowIfNotWritable(destination);
        var converter = Converter();
        var report = await RenderJsonAsync(reportPath, json, options, cancellationToken);
        await converter.ConvertToStreamAsync(Request(report, options), destination, cancellationToken);
    }

    public async Task<byte[]> RenderMergedPdfAsync(IReadOnlyList<ReportPart> parts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0) throw new ArgumentException("There is nothing to merge.", nameof(parts));
        if (parts.Any(p => p is null || (p.Model is not null && p.Json is not null)))
            throw new ArgumentException("Each part needs a report path and at most one of Model and Json.", nameof(parts));

        if (parts.Count > 1 && parts.Any(p => p.Options?.PdfA is not null))
            throw new ArgumentException("Merging does not keep PDF/A conformance. Produce these documents separately.", nameof(parts));

        var converter = Converter();

        // All templates first, so that a bad part fails before any time is spent printing.
        var requests = new List<PdfConversionRequest>(parts.Count);
        foreach (var part in parts)
        {
            var report = part.Json is { } json
                ? await RenderJsonAsync(part.ReportPath, json, part.Options, cancellationToken)
                : await RenderModelAsync(part.ReportPath, part.Model, part.Options, cancellationToken);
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

    private Task<RenderedReport> RenderModelAsync(
        string reportPath, object? model, RenderOptions? options, CancellationToken cancellationToken)
    {
        // Checked here so that it holds for every renderer.
        Tenants.Validate(options?.Tenant);
        return RendererFor(reportPath).RenderAsync(reportPath, model, options ?? Defaults, cancellationToken);
    }

    private Task<RenderedReport> RenderJsonAsync(
        string reportPath, string json, RenderOptions? options, CancellationToken cancellationToken)
    {
        Tenants.Validate(options?.Tenant);
        return RendererFor(reportPath).RenderFromJsonAsync(reportPath, json, options ?? Defaults, cancellationToken);
    }

    /// <summary>What applies to HTML and PDF alike.</summary>
    private string Decorate(RenderedReport report, RenderOptions? options)
    {
        var html = report.Html;
        if (options?.InlineLocalAssets ?? settings.Value.InlineLocalAssets)
            html = inliner.Inline(html, report.ReportPath, Tenants.Validate(options?.Tenant));
        var watermark = options?.Watermark ?? settings.Value.Watermark;
        return string.IsNullOrEmpty(watermark) ? html : Watermark.Inject(html, watermark);
    }

    private IReportRenderer RendererFor(string reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath)) throw new ReportPathException("A report path is required.");
        return renderers.LastOrDefault(r => r.CanRender(reportPath))
            ?? throw new ReportPathException($"'{reportPath}' is not a kind of report that can be rendered.");
    }

    private IPdfConverter Converter() => converters.LastOrDefault()
        ?? throw new ReportPdfException(
            "No PDF converter is registered. Add the AspNet.Core.ReportForge.Playwright package and call " +
            "AddReportForge(...).AddPlaywrightPdfConverter().");

    private static void ThrowIfNotWritable(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The stream cannot be written to.", nameof(destination));
    }

    private PdfConversionRequest Request(RenderedReport report, PdfRenderOptions? options)
    {
        var html = Decorate(report, options);
        if (settings.Value.InjectPrintStyles) html = PrintStyles.Inject(html);
        return new PdfConversionRequest(html, report.ReportPath, options ?? new());
    }

    private Task<byte[]> ConvertAsync(
        IPdfConverter converter, RenderedReport report, PdfRenderOptions? options, CancellationToken cancellationToken) =>
        converter.ConvertAsync(Request(report, options), cancellationToken);
}
