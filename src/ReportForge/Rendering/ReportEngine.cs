using ReportForge.Security;

namespace ReportForge.Rendering;

internal sealed class ReportEngine(ReportPathResolver paths, RazorFileRenderer renderer) : IReportEngine
{
    public async Task<string> RenderHtmlAsync(string reportPath, object? model = null, CancellationToken cancellationToken = default) =>
        await renderer.RenderAsync(Resolve(reportPath), type => DynamicJsonModelBinder.FromObject(type, model), cancellationToken);

    public async Task<string> RenderHtmlFromJsonAsync(string reportPath, string json, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        return await renderer.RenderAsync(Resolve(reportPath), type => DynamicJsonModelBinder.FromJson(type, json), cancellationToken);
    }

    private string Resolve(string reportPath) => paths.Resolve(reportPath, ".cshtml");
}
