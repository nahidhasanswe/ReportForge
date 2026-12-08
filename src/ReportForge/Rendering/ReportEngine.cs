using Microsoft.Extensions.Options;
using ReportForge.Security;

namespace ReportForge.Rendering;

internal sealed class ReportEngine(
    ReportPathResolver paths, RazorFileRenderer renderer, IPdfConverter converter, IOptions<ReportForgeOptions> settings)
    : IReportEngine
{
    public async Task<string> RenderHtmlAsync(string reportPath, object? model = null, CancellationToken cancellationToken = default) =>
        await renderer.RenderAsync(Resolve(reportPath), type => DynamicJsonModelBinder.FromObject(type, model), cancellationToken);

    public async Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        return await renderer.RenderAsync(Resolve(reportPath), type => DynamicJsonModelBinder.FromJson(type, json), cancellationToken);
    }

    public async Task<byte[]> RenderPdfAsync(string reportPath, object? model = null, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var html = await RenderHtmlAsync(reportPath, model, cancellationToken);
        return await ConvertAsync(reportPath, html, options, cancellationToken);
    }

    public async Task<byte[]> RenderPdfFromJsonAsync(string reportPath, string json, PdfRenderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var html = await RenderHtmlFromJsonAsync(reportPath, json, cancellationToken);
        return await ConvertAsync(reportPath, html, options, cancellationToken);
    }

    private Task<byte[]> ConvertAsync(string reportPath, string html, PdfRenderOptions? options, CancellationToken cancellationToken)
    {
        if (settings.Value.InjectPrintStyles) html = PrintStyles.Inject(html);
        return converter.ConvertAsync(new PdfConversionRequest(html, Resolve(reportPath), options ?? new()), cancellationToken);
    }

    private string Resolve(string reportPath) => paths.Resolve(reportPath, ".cshtml");
}
